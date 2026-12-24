using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NotificationSystem.Application.Diagnostics;
using NotificationSystem.Application.Outbox;
using NotificationSystem.Contracts.Messaging;
using NotificationSystem.Domain.Configuration;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace NotificationSystem.Infrastructure.Messaging;

/// <summary>
/// Publishes with publisher confirms. The client library matches every confirmation, negative confirmation and returned
/// message to the publish call it belongs to, so awaiting <c>BasicPublishAsync</c> means "the broker has it".
/// </summary>
public sealed class RabbitMqPublisher(
    RabbitMqConnection connection, RabbitMqTopology topology, IOptions<RabbitMqOptions> options, ILogger<RabbitMqPublisher> logger)
    : IMessagePublisher, IAsyncDisposable
{
    private const int MaximumOutstandingConfirmations = 1000;

    private readonly RabbitMqOptions _options = options.Value;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IChannel? _channel;
    private volatile bool _topologyIsSuspect;

    public async Task<PublishResult> PublishAsync(
        NotificationDeliveryMessage message, string? traceParent, CancellationToken cancellationToken)
    {
        ActivityContext.TryParse(traceParent, null, isRemote: true, out var parent);
        using var activity = NotificationDiagnostics.Source.StartActivity("outbox publish", ActivityKind.Producer, parent);
        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("messaging.message.id", message.MessageId);
        activity?.SetTag("notification.id", message.NotificationId);
        activity?.SetTag("notification.effective_score", message.EffectiveRankingScore);
        activity?.SetTag("notification.broker_priority", message.BrokerPriority);

        var properties = new BasicProperties
        {
            MessageId = message.MessageId.ToString(),
            CorrelationId = message.CorrelationId,
            Type = NotificationDeliveryMessage.MessageType,
            ContentType = "application/json",
            DeliveryMode = DeliveryModes.Persistent,
            Priority = (byte)message.BrokerPriority,
            Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
            Headers = new Dictionary<string, object?>
            {
                [MessageHeaders.SchemaVersion] = message.SchemaVersion,
                [MessageHeaders.Channel] = message.Channel,
                [MessageHeaders.NotificationType] = message.NotificationType,
                [MessageHeaders.EffectiveRankingScore] = message.EffectiveRankingScore,
                [MessageHeaders.TraceParent] = activity?.Id ?? traceParent,
            },
        };

        var routingKey = _options.For(Enum.Parse<NotificationChannel>(message.Channel)).RoutingKey;
        var result = await SendAsync(_options.Exchange, routingKey, properties, MessageSerializer.SerializeToBytes(message), cancellationToken);
        if (result.Outcome != PublishOutcome.Confirmed)
        {
            activity?.SetStatus(ActivityStatusCode.Error, result.Outcome.ToString());
        }

        return result;
    }

    /// <summary>
    /// Sends a copy of a received message to the shortest retry queue that covers the delay. The copy keeps its
    /// identifier, priority and body.
    /// </summary>
    public async Task<PublishResult> PublishRetryAsync(
        NotificationChannel channel, IReadOnlyBasicProperties original, ReadOnlyMemory<byte> body, TimeSpan delay, int attempt,
        string reason, CancellationToken cancellationToken)
    {
        var tiers = _options.GetRetryTiers();
        var tier = tiers.FirstOrDefault(candidate => candidate >= delay, tiers[^1]);
        var wait = delay < tier ? delay : tier;

        var properties = new BasicProperties(original)
        {
            Expiration = ((long)Math.Max(1, wait.TotalMilliseconds)).ToString(),
            Headers = new Dictionary<string, object?>(original.Headers ?? new Dictionary<string, object?>())
            {
                [MessageHeaders.Attempt] = attempt,
                [MessageHeaders.RetryReason] = reason,
            },
        };

        return await SendAsync(_options.RetryExchange, _options.For(channel).RetryRoutingKey(tier), properties, body, cancellationToken);
    }

    public async Task<NotificationChannel> GetAcceptingChannelsAsync(int maximumQueueDepth, CancellationToken cancellationToken)
    {
        try
        {
            var channel = await GetChannelAsync(cancellationToken);
            var accepting = NotificationChannel.None;
            foreach (var candidate in NotificationChannelExtensions.All)
            {
                if (maximumQueueDepth <= 0
                    || await channel.MessageCountAsync(_options.For(candidate).Queue, cancellationToken) < maximumQueueDepth)
                {
                    accepting |= candidate;
                }
            }

            return accepting;
        }
        catch (Exception exception) when (IsBrokerProblem(exception, cancellationToken))
        {
            logger.LogWarning("RabbitMQ is unavailable; messages stay in the outbox ({Error})", exception.Message);
            return NotificationChannel.None;
        }
    }

    private async Task<PublishResult> SendAsync(
        string exchange, string routingKey, BasicProperties properties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        try
        {
            var channel = await GetChannelAsync(cancellationToken);

            // "mandatory" makes the broker return a message that no queue would receive instead of dropping it.
            await channel.BasicPublishAsync(exchange, routingKey, mandatory: true, properties, body, cancellationToken);
            return PublishResult.Confirmed;
        }
        catch (PublishException exception) when (exception.IsReturn)
        {
            _topologyIsSuspect = true; // a queue or binding is missing: declare everything again before the next publish
            return new PublishResult(PublishOutcome.Unroutable, exception.Message);
        }
        catch (PublishException exception)
        {
            return new PublishResult(PublishOutcome.Rejected, exception.Message);
        }
        catch (OperationCanceledException)
        {
            return new PublishResult(PublishOutcome.TimedOut, "No confirmation arrived in time.");
        }
        catch (Exception exception) when (IsBrokerProblem(exception, cancellationToken))
        {
            return new PublishResult(PublishOutcome.BrokerUnavailable, exception.Message);
        }
    }

    private async Task<IChannel> GetChannelAsync(CancellationToken cancellationToken)
    {
        if (_channel is { IsOpen: true } current && !_topologyIsSuspect)
        {
            return current;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_channel is { IsOpen: true } opened && !_topologyIsSuspect)
            {
                return opened;
            }

            if (_channel is not { IsOpen: true })
            {
                if (_channel is not null)
                {
                    await _channel.DisposeAsync();
                    _channel = null;
                }

                var broker = await connection.GetAsync(cancellationToken);
                _channel = await broker.CreateChannelAsync(
                    new CreateChannelOptions(
                        publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true,
                        outstandingPublisherConfirmationsRateLimiter: new ThrottlingRateLimiter(MaximumOutstandingConfirmations)),
                    cancellationToken);
            }

            await topology.DeclareAsync(_channel, cancellationToken);
            _topologyIsSuspect = false;
            return _channel;
        }
        finally
        {
            _gate.Release();
        }
    }

    internal static bool IsBrokerProblem(Exception exception, CancellationToken cancellationToken) => exception
        is RabbitMQClientException or IOException or ObjectDisposedException or TimeoutException or System.Net.Sockets.SocketException
        || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    public async ValueTask DisposeAsync()
    {
        if (_channel is not null)
        {
            await _channel.DisposeAsync();
        }

        _gate.Dispose();
    }
}
