using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NotificationSystem.Application.Delivery;
using NotificationSystem.Application.Diagnostics;
using NotificationSystem.Application.Outbox;
using NotificationSystem.Contracts.Messaging;
using NotificationSystem.Domain.Configuration;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace NotificationSystem.Infrastructure.Messaging;

/// <summary>
/// Consumes one channel's queue with manual acknowledgements. A message is acknowledged only after its result is
/// stored in SQL Server, so losing this process at any moment makes RabbitMQ deliver the message again.
/// </summary>
public sealed class RabbitMqDeliveryConsumer(
    NotificationChannel notificationChannel,
    RabbitMqConnection connection,
    RabbitMqTopology topology,
    RabbitMqPublisher publisher,
    IServiceScopeFactory scopes,
    IOptions<RabbitMqOptions> options,
    ILogger<RabbitMqDeliveryConsumer> logger) : BackgroundService
{
    private static readonly TimeSpan MaximumPause = TimeSpan.FromSeconds(30);

    private readonly RabbitMqOptions _options = options.Value;
    private readonly CancellationTokenSource _abandonWork = new();
    private int _inFlight;
    private int _consecutiveInfrastructureFailures;

    public bool IsConsuming { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeUntilClosedAsync(() => failures = 0, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning("The {Channel} consumer cannot run: {Error}", notificationChannel, exception.Message);
            }
            finally
            {
                IsConsuming = false;
            }

            if (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(GetPause(++failures), stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    /// <summary>One session: a channel, a subscription, and a wait until either breaks or the host stops.</summary>
    private async Task ConsumeUntilClosedAsync(Action onStarted, CancellationToken stoppingToken)
    {
        var broker = await connection.GetAsync(stoppingToken);
        await using var channel = await broker.CreateChannelAsync(
            new CreateChannelOptions(false, false, consumerDispatchConcurrency: _options.ConsumerConcurrency), stoppingToken);
        await topology.DeclareAsync(channel, stoppingToken);
        await channel.BasicQosAsync(prefetchSize: 0, _options.PrefetchCount, global: false, stoppingToken);

        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.ChannelShutdownAsync += (_, _) =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) => HandleAsync(channel, delivery, stoppingToken);
        consumer.UnregisteredAsync += (_, _) =>
        {
            closed.TrySetResult(); // the broker cancels a consumer when its queue is deleted
            return Task.CompletedTask;
        };

        var queue = _options.For(notificationChannel).Queue;
        var tag = await channel.BasicConsumeAsync(queue, autoAck: false, consumer, stoppingToken);
        IsConsuming = true;
        onStarted();
        logger.LogInformation("Consuming {Queue} with prefetch {Prefetch} and concurrency {Concurrency}",
            queue, _options.PrefetchCount, _options.ConsumerConcurrency);

        await closed.Task.WaitAsync(stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        if (stoppingToken.IsCancellationRequested && channel.IsOpen)
        {
            await DrainAsync(channel, tag);
        }
    }

    /// <summary>
    /// Graceful shutdown: stop receiving, let running deliveries finish and acknowledge, then close. Prefetched messages
    /// that were never started go back to the queue when the channel closes.
    /// </summary>
    private async Task DrainAsync(IChannel channel, string consumerTag)
    {
        await channel.BasicCancelAsync(consumerTag, noWait: true);
        var deadline = Stopwatch.StartNew();
        while (Volatile.Read(ref _inFlight) > 0 && deadline.Elapsed < TimeSpan.FromSeconds(_options.ShutdownTimeoutSeconds))
        {
            await Task.Delay(50);
        }

        var abandoned = Volatile.Read(ref _inFlight);
        if (abandoned > 0)
        {
            logger.LogWarning("Shutdown abandons {Count} running deliveries; their leases will expire", abandoned);
            await _abandonWork.CancelAsync();
        }
    }

    private async Task HandleAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken stoppingToken)
    {
        if (stoppingToken.IsCancellationRequested)
        {
            return; // not acknowledged, so the broker keeps it
        }

        Interlocked.Increment(ref _inFlight);
        try
        {
            await ProcessAsync(channel, delivery, _abandonWork.Token);
            Volatile.Write(ref _consecutiveInfrastructureFailures, 0);
        }
        catch (OperationCanceledException) when (_abandonWork.IsCancellationRequested)
        {
            // The message stays unacknowledged and is delivered again.
        }
        catch (Exception exception)
        {
            await ReturnAfterPauseAsync(channel, delivery.DeliveryTag, exception, stoppingToken);
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }

    private async Task ProcessAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken cancellationToken)
    {
        // The library reuses the buffer after this handler's first await.
        var body = delivery.Body.ToArray();
        await using var scope = scopes.CreateAsyncScope();
        var processor = scope.ServiceProvider.GetRequiredService<DeliveryProcessor>();

        NotificationDeliveryMessage message;
        try
        {
            message = MessageSerializer.Parse(body, notificationChannel);
        }
        catch (InvalidMessageContractException exception)
        {
            await processor.RecordInvalidMessageAsync(Encoding.UTF8.GetString(body), exception.Message, cancellationToken);
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, cancellationToken);
            return;
        }

        using var activity = StartActivity(delivery, message);
        using var logScope = logger.BeginScope(new Dictionary<string, object>
        {
            ["CorrelationId"] = message.CorrelationId,
            ["MessageId"] = message.MessageId,
            ["NotificationId"] = message.NotificationId,
            ["DeliveryId"] = message.DeliveryId,
        });
        logger.LogInformation("Message {MessageId} received (priority {Priority}, redelivered {Redelivered})",
            message.MessageId, delivery.BasicProperties.Priority, delivery.Redelivered);

        var result = await processor.ProcessAsync(message, cancellationToken);
        activity?.SetTag("notification.outcome", result.Outcome.ToString());

        // The result is stored. Only now is the broker told what to do with the message.
        switch (result.Outcome)
        {
            case ProcessingOutcome.Completed or ProcessingOutcome.Duplicate:
                await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken);
                break;

            case ProcessingOutcome.DeadLetter:
                await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, cancellationToken);
                break;

            case ProcessingOutcome.Retry or ProcessingOutcome.Deferred:
                var published = await publisher.PublishRetryAsync(
                    notificationChannel, delivery.BasicProperties, body, result.Delay, result.Attempt, result.Reason ?? "", cancellationToken);
                if (published.Outcome != PublishOutcome.Confirmed)
                {
                    throw new InvalidOperationException($"The retry copy was not confirmed: {published.Outcome} {published.Error}");
                }

                // The copy is safe, so the original can go. A crash in between leaves two copies, which is harmless.
                await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken);
                break;
        }
    }

    /// <summary>
    /// The database or broker failed, so nothing can be decided. Waiting before returning the message turns an outage
    /// into a slow retry instead of a tight redelivery loop. Prefetch limits how many messages can wait like this.
    /// </summary>
    private async Task ReturnAfterPauseAsync(IChannel channel, ulong deliveryTag, Exception exception, CancellationToken stoppingToken)
    {
        var pause = GetPause(Interlocked.Increment(ref _consecutiveInfrastructureFailures));
        logger.LogError(exception, "Infrastructure failure in the {Channel} consumer; returning the message in {Pause}", notificationChannel, pause);
        await Task.Delay(pause, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        try
        {
            if (channel.IsOpen)
            {
                await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: true, CancellationToken.None);
            }
        }
        catch (Exception nackException) when (RabbitMqPublisher.IsBrokerProblem(nackException, CancellationToken.None))
        {
            // A closed channel has already returned the message to the queue.
        }
    }

    private Activity? StartActivity(BasicDeliverEventArgs delivery, NotificationDeliveryMessage message)
    {
        var parent = default(ActivityContext);
        if (delivery.BasicProperties.Headers?.TryGetValue(MessageHeaders.TraceParent, out var header) == true && header is byte[] bytes)
        {
            ActivityContext.TryParse(Encoding.UTF8.GetString(bytes), null, isRemote: true, out parent);
        }

        var activity = NotificationDiagnostics.Source.StartActivity(
            $"{notificationChannel.ToString().ToLowerInvariant()} deliver", ActivityKind.Consumer, parent);
        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("messaging.message.id", message.MessageId);
        activity?.SetTag("notification.id", message.NotificationId);
        return activity;
    }

    private static TimeSpan GetPause(int failures) =>
        TimeSpan.FromSeconds(Math.Min(MaximumPause.TotalSeconds, Math.Pow(2, Math.Min(failures - 1, 10))));

    public override void Dispose()
    {
        _abandonWork.Dispose();
        base.Dispose();
    }
}
