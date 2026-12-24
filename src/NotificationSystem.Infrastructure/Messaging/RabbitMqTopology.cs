using Microsoft.Extensions.Options;
using NotificationSystem.Domain.Configuration;
using RabbitMQ.Client;

namespace NotificationSystem.Infrastructure.Messaging;

/// <summary>
/// Declares the exchanges and queues. Declaring is idempotent, so every process does it and the start order of the
/// services does not matter.
/// </summary>
/// <remarks>
/// The main queues are durable <b>classic</b> queues with <c>x-max-priority</c>. They live on one node, so losing that
/// node makes them unavailable until it returns. See docs/11-RabbitMQ-Architecture.md for the comparison with quorum
/// queues, whose strict priorities exist only since RabbitMQ 4.3.
/// </remarks>
public sealed class RabbitMqTopology(IOptions<RabbitMqOptions> options)
{
    private readonly RabbitMqOptions _options = options.Value;

    public async Task DeclareAsync(IChannel channel, CancellationToken cancellationToken)
    {
        foreach (var exchange in new[] { _options.Exchange, _options.RetryExchange, _options.DeadLetterExchange })
        {
            await channel.ExchangeDeclareAsync(exchange, ExchangeType.Direct, durable: true, autoDelete: false, cancellationToken: cancellationToken);
        }

        foreach (var notificationChannel in NotificationChannelExtensions.All)
        {
            await DeclareChannelAsync(channel, _options.For(notificationChannel), cancellationToken);
        }
    }

    private async Task DeclareChannelAsync(IChannel channel, ChannelTopology names, CancellationToken cancellationToken)
    {
        // Rejected messages go to the dead-letter queue.
        await DeclareQueueAsync(channel, names.Queue, _options.Exchange, names.RoutingKey, new Dictionary<string, object?>
        {
            ["x-queue-type"] = "classic",
            ["x-max-priority"] = (int)_options.MaximumPriority,
            ["x-dead-letter-exchange"] = _options.DeadLetterExchange,
            ["x-dead-letter-routing-key"] = names.DeadLetterRoutingKey,
        }, cancellationToken);

        // Nobody consumes a retry queue. A message waits there until it expires, and expiry returns it to the main queue.
        foreach (var tier in _options.GetRetryTiers())
        {
            await DeclareQueueAsync(channel, names.RetryQueue(tier), _options.RetryExchange, names.RetryRoutingKey(tier), new Dictionary<string, object?>
            {
                ["x-queue-type"] = "classic",
                ["x-message-ttl"] = (long)tier.TotalMilliseconds,
                ["x-dead-letter-exchange"] = _options.Exchange,
                ["x-dead-letter-routing-key"] = names.RoutingKey,
            }, cancellationToken);
        }

        // Bounded, because the FailedMessages table is the record used for inspection and replay.
        await DeclareQueueAsync(channel, names.DeadLetterQueue, _options.DeadLetterExchange, names.DeadLetterRoutingKey, new Dictionary<string, object?>
        {
            ["x-queue-type"] = "classic",
            ["x-message-ttl"] = (long)TimeSpan.FromDays(_options.DeadLetterRetentionDays).TotalMilliseconds,
        }, cancellationToken);
    }

    private static async Task DeclareQueueAsync(
        IChannel channel, string queue, string exchange, string routingKey, Dictionary<string, object?> arguments, CancellationToken cancellationToken)
    {
        await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments, cancellationToken: cancellationToken);
        await channel.QueueBindAsync(queue, exchange, routingKey, cancellationToken: cancellationToken);
    }
}
