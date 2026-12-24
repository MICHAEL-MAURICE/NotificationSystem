using Microsoft.Extensions.Options;
using NotificationSystem.Domain.Configuration;
using RabbitMQ.Client;

namespace NotificationSystem.Infrastructure.Messaging;

/// <summary>Reads the number of ready messages in the main, retry and dead-letter queues.</summary>
public sealed class QueueDepthReader(RabbitMqConnection connection, RabbitMqTopology topology, IOptions<RabbitMqOptions> options)
{
    public async Task<IReadOnlyDictionary<string, long>> ReadAsync(CancellationToken cancellationToken)
    {
        var broker = await connection.GetAsync(cancellationToken);
        await using var channel = await broker.CreateChannelAsync(cancellationToken: cancellationToken);
        await topology.DeclareAsync(channel, cancellationToken);

        var depths = new Dictionary<string, long>();
        foreach (var names in NotificationChannelExtensions.All.Select(options.Value.For))
        {
            foreach (var queue in new[] { names.Queue, names.DeadLetterQueue }.Concat(options.Value.GetRetryTiers().Select(names.RetryQueue)))
            {
                depths[queue] = await channel.MessageCountAsync(queue, cancellationToken);
            }
        }

        return depths;
    }
}
