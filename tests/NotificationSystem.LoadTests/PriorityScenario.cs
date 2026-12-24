using System.Text;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace NotificationSystem.LoadTests;

/// <summary>Scenario I. Observes RabbitMQ itself, without the rest of the system.</summary>
public static class PriorityScenario
{
    public static async Task RunAsync(Arguments arguments, Report report)
    {
        await using var connection = await new ConnectionFactory { Uri = arguments.Rabbit }.CreateConnectionAsync();
        report.Line($"Broker: RabbitMQ {Encoding.UTF8.GetString((byte[])connection.ServerProperties!["version"]!)}");
        report.Line();

        foreach (var type in new[] { "classic", "quorum" })
        {
            report.Line($"**{type} queue**");
            report.Line();
            await BacklogAsync(connection, report, type);
            await PrefetchAsync(connection, report, type);
            await StarvationAsync(connection, report, type);
        }
    }

    /// <summary>200 messages of each priority arrive in random order before the consumer starts.</summary>
    private static async Task BacklogAsync(IConnection connection, Report report, string type)
    {
        await using var lab = await QueueLab.CreateAsync(connection, type);
        var priorities = Enumerable.Range(0, 800).Select(i => (byte)(i % 4)).ToArray();
        new Random(1).Shuffle(priorities);
        await lab.PublishAsync(priorities);
        var order = await lab.ConsumeAsync(prefetch: 1, count: 800);
        report.Table(
            ["Backlog of 800, prefetch 1: priority", "First position", "Last position"],
            order.Select((priority, index) => (priority, Position: index + 1)).GroupBy(item => item.priority).OrderByDescending(group => group.Key)
                .Select(group => new object[] { (int)group.Key, group.Min(item => item.Position), group.Max(item => item.Position) }));
    }

    /// <summary>An urgent message arrives while the consumer works on a low-priority backlog.</summary>
    private static async Task PrefetchAsync(IConnection connection, Report report, string type)
    {
        var rows = new List<object[]>();
        foreach (var prefetch in new ushort[] { 1, 16, 100 })
        {
            await using var lab = await QueueLab.CreateAsync(connection, type);
            await lab.PublishAsync(Enumerable.Repeat((byte)0, 300));
            var order = await lab.ConsumeAsync(prefetch, count: 301, async (_, position) =>
            {
                if (position == 1)
                {
                    await Task.Delay(300); // lets the broker fill the prefetch window
                    await lab.PublishAsync([3]);
                    await Task.Delay(300);
                }
            });
            rows.Add([(int)prefetch, order.IndexOf(3)]);
        }

        report.Table(["Prefetch", "Low-priority messages handled before the urgent one"], rows);
    }

    /// <summary>
    /// Continuous overload: every handled urgent message is replaced by a new one, so urgent messages never run out.
    /// Whatever low-priority messages are delivered anyway show how far the queue protects them from starvation.
    /// </summary>
    private static async Task StarvationAsync(IConnection connection, Report report, string type)
    {
        const int waiting = 200;
        const int handled = 3000;
        var rows = new List<object[]>();
        foreach (var prefetch in new ushort[] { 1, 16 })
        {
            await using var lab = await QueueLab.CreateAsync(connection, type);
            await lab.PublishAsync(Enumerable.Repeat((byte)0, waiting).Concat(Enumerable.Repeat((byte)3, waiting)));
            var order = await lab.ConsumeAsync(prefetch, handled, async (priority, _) =>
            {
                if (priority == 3)
                {
                    await lab.PublishAsync([3]);
                }
            });
            var low = order.Count(priority => priority == 0);
            rows.Add([handled, (int)prefetch, waiting, low, low == 0 ? "never" : $"{order.IndexOf(0) + 1:N0}"]);
        }

        report.Table(
            ["Sustained urgent load: messages handled", "Prefetch", "Low-priority waiting", "Low-priority handled", "Position of the first one"], rows);
    }

    private sealed class QueueLab : IAsyncDisposable
    {
        private readonly IConnection _connection;
        private readonly IChannel _publisher;
        private readonly string _queue;
        private readonly byte _offset;

        private QueueLab(IConnection connection, IChannel publisher, string queue, byte offset) =>
            (_connection, _publisher, _queue, _offset) = (connection, publisher, queue, offset);

        public static async Task<QueueLab> CreateAsync(IConnection connection, string type)
        {
            var publisher = await connection.CreateChannelAsync(new CreateChannelOptions(true, true)); // each publish waits for its confirmation
            var arguments = new Dictionary<string, object?> { ["x-queue-type"] = type };
            if (type == "classic")
            {
                arguments["x-max-priority"] = 3; // quorum queues need no declaration
            }

            var name = $"loadtest.priority.{type}.{Guid.NewGuid():N}";
            await publisher.QueueDeclareAsync(name, durable: true, exclusive: false, autoDelete: false, arguments);

            // The .NET client leaves out a priority of 0, and a quorum queue treats a missing priority as 4. Levels 0 to 3
            // are therefore sent as 1 to 4 to a quorum queue. A classic queue treats a missing priority as 0.
            return new QueueLab(connection, publisher, name, offset: type == "quorum" ? (byte)1 : (byte)0);
        }

        public async Task PublishAsync(IEnumerable<byte> priorities)
        {
            foreach (var priority in priorities)
            {
                await _publisher.BasicPublishAsync("", _queue, mandatory: true, new BasicProperties { Priority = (byte)(priority + _offset), Persistent = true }, new[] { priority });
            }
        }

        /// <summary>Handles one message at a time. <paramref name="beforeAck"/> receives the priority and the position.</summary>
        public async Task<List<byte>> ConsumeAsync(ushort prefetch, int count, Func<byte, int, Task>? beforeAck = null)
        {
            await using var channel = await _connection.CreateChannelAsync();
            await channel.BasicQosAsync(0, prefetch, global: false);
            var order = new List<byte>();
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var consumer = new AsyncEventingBasicConsumer(channel);
            consumer.ReceivedAsync += async (_, delivery) =>
            {
                if (order.Count >= count)
                {
                    return;
                }

                order.Add(delivery.Body.Span[0]);
                if (beforeAck is not null)
                {
                    await beforeAck(order[^1], order.Count);
                }

                await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false);
                if (order.Count == count)
                {
                    done.TrySetResult();
                }
            };
            await channel.BasicConsumeAsync(_queue, autoAck: false, consumer);
            await done.Task.WaitAsync(TimeSpan.FromMinutes(2));
            return order;
        }

        public async ValueTask DisposeAsync()
        {
            await _publisher.QueueDeleteAsync(_queue);
            await _publisher.DisposeAsync();
        }
    }
}
