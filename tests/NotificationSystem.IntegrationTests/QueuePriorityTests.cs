using System.Text;
using NotificationSystem.Domain.Configuration;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace NotificationSystem.IntegrationTests;

/// <summary>Scenario I: what a RabbitMQ classic priority queue really does.</summary>
public sealed class QueuePriorityTests(Containers containers) : SystemTest(containers)
{
    private string Queue => TestSystem.QueueName(NotificationChannel.SignalR);

    [Fact]
    public async Task A_backlog_is_delivered_by_priority_and_first_in_first_out_within_a_priority()
    {
        var channel = await System.OpenChannelAsync();
        foreach (var name in new[] { "0a", "3a", "1a", "0b", "2a", "3b", "1b" })
        {
            await PublishAsync(channel, name);
        }

        Assert.Equal(["3a", "3b", "2a", "1a", "1b", "0a", "0b"], await ConsumeAsync(channel, prefetch: 1, count: 7));
    }

    [Fact]
    public async Task A_priority_above_the_maximum_is_treated_as_the_maximum()
    {
        var channel = await System.OpenChannelAsync();
        await PublishAsync(channel, "3a");
        await PublishAsync(channel, "9a");

        Assert.Equal(["3a", "9a"], await ConsumeAsync(channel, prefetch: 1, count: 2));
    }

    [Theory]
    [InlineData(1, 1)] // only the message already held by the consumer goes first
    [InlineData(5, 5)] // five low-priority messages were already prefetched
    public async Task An_urgent_message_waits_for_everything_already_prefetched(ushort prefetch, int expectedPosition)
    {
        var channel = await System.OpenChannelAsync();
        for (var i = 0; i < 10; i++)
        {
            await PublishAsync(channel, $"0-{i}");
        }

        var order = await ConsumeAsync(channel, prefetch, count: 11, beforeFirstAck: () => PublishAsync(channel, "3-urgent"));

        Assert.Equal(expectedPosition, order.IndexOf("3-urgent"));
    }

    private Task PublishAsync(IChannel channel, string name) => channel.BasicPublishAsync(
        "", Queue, mandatory: true, new BasicProperties { Priority = (byte)(name[0] - '0') }, Encoding.UTF8.GetBytes(name), Cancel).AsTask();

    /// <summary>Consumes one message at a time and returns the order.</summary>
    private async Task<List<string>> ConsumeAsync(IChannel publisher, ushort prefetch, int count, Func<Task>? beforeFirstAck = null)
    {
        await TestSystem.Eventually(async () => await publisher.MessageCountAsync(Queue, Cancel) > 0);
        await Task.Delay(200, Cancel);
        var channel = await System.OpenChannelAsync();
        await channel.BasicQosAsync(0, prefetch, false, Cancel);
        var order = new List<string>();
        var done = new TaskCompletionSource();
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            if (order.Count == 0 && beforeFirstAck is not null)
            {
                await Task.Delay(300); // the broker fills the prefetch window
                await beforeFirstAck();
                await Task.Delay(300);
            }

            order.Add(Encoding.UTF8.GetString(delivery.Body.Span));
            await channel.BasicAckAsync(delivery.DeliveryTag, false);
            if (order.Count == count)
            {
                done.SetResult();
            }
        };
        await channel.BasicConsumeAsync(Queue, autoAck: false, consumer, Cancel);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20), Cancel);
        return order;
    }
}
