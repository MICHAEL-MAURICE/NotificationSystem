using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Outbox;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Messaging;
using NotificationSystem.Domain.Notifications;
using RabbitMQ.Client;

namespace NotificationSystem.IntegrationTests;

/// <summary>From the outbox table to a real RabbitMQ queue.</summary>
public sealed class PublishingTests(Containers containers) : SystemTest(containers)
{
    [Theory]
    [InlineData("SecurityAlert", 0, 3, 100)]
    [InlineData("ImportantAnnouncement", 0, 2, 80)]
    [InlineData("CommentCreated", 0, 1, 50)]
    [InlineData("LikeReceived", 0, 0, 20)]
    [InlineData("LikeReceived", 61, 1, 44)] // Scenario H: aging moves it to the next priority
    public async Task The_message_carries_the_priority_of_its_effective_score(string type, int ageMinutes, byte priority, int score)
    {
        var id = await System.CreateNotificationAsync(type, "user-1", SignalR);
        if (ageMinutes > 0)
        {
            await System.SetOutboxAgeAsync(id, TimeSpan.FromMinutes(ageMinutes));
        }

        Assert.Equal(1, (await TestSystem.DispatchAsync(System.CreatePublisher())).Published);

        var channel = await System.OpenChannelAsync();
        var received = await channel.BasicGetAsync(TestSystem.QueueName(NotificationChannel.SignalR), autoAck: true, Cancel);
        var message = MessageSerializer.Parse(received!.Body.Span, NotificationChannel.SignalR);
        var outbox = await System.GetOutboxAsync(id, NotificationChannel.SignalR);
        Assert.Equal(priority, received.BasicProperties.Priority);
        Assert.Equal((score, priority), (message.EffectiveRankingScore, (byte)message.BrokerPriority));
        Assert.Equal(outbox.Id.ToString(), received.BasicProperties.MessageId);
        Assert.Equal("correlation", received.BasicProperties.CorrelationId);
        Assert.Equal(DeliveryModes.Persistent, received.BasicProperties.DeliveryMode);
        Assert.Equal((OutboxStatus.Published, score, priority), (outbox.Status, outbox.PublishedRankingScore, outbox.PublishedPriority));
    }

    [Fact]
    public async Task Scenario_G_a_batch_is_published_in_rank_order()
    {
        foreach (var type in new[] { "LikeReceived", "SecurityAlert", "CommentCreated", "ImportantAnnouncement" })
        {
            await System.CreateNotificationAsync(type, "user-1", SignalR);
        }

        var publisher = System.CreatePublisher(null, ("Outbox:BatchSize", "2"));
        await TestSystem.DispatchAsync(publisher);

        await using var db = System.CreateDbContext();
        var published = await db.OutboxMessages.Where(row => row.Status == OutboxStatus.Published).Select(row => row.BaseRankingScore).ToListAsync(Cancel);
        Assert.Equal([80, 100], published.Order());
    }

    [Fact]
    public async Task An_unroutable_message_is_not_marked_as_published_and_succeeds_once_the_queue_exists()
    {
        var id = await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);
        var publisher = System.CreatePublisher(null, ("Outbox:MaximumQueueDepth", "0"));
        await TestSystem.DispatchAsync(publisher); // declares the topology
        var second = await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);
        var channel = await System.OpenChannelAsync();
        await channel.QueueDeleteAsync(TestSystem.QueueName(NotificationChannel.SignalR), cancellationToken: Cancel);

        Assert.Equal(0, (await TestSystem.DispatchAsync(publisher)).Published);
        var outbox = await System.GetOutboxAsync(second, NotificationChannel.SignalR);
        Assert.Equal(OutboxStatus.RetryScheduled, outbox.Status);
        Assert.StartsWith("Unroutable", outbox.LastError);
        Assert.NotEqual(id, second);

        // The publisher noticed the missing queue and declares it again.
        await TestSystem.Eventually(async () => (await TestSystem.DispatchAsync(publisher)).Published == 1);
    }

    [Fact]
    public async Task A_message_that_can_never_be_published_reaches_a_terminal_state()
    {
        var id = await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);
        var publisher = System.CreatePublisher(
            services => services.Replace(ServiceDescriptor.Singleton<IMessagePublisher>(new RejectingPublisher())),
            ("Outbox:MaximumRetryAttempts", "3"), ("Outbox:RetryBaseDelaySeconds", "0.01"));

        await TestSystem.Eventually(async () =>
        {
            await TestSystem.DispatchAsync(publisher);
            return (await System.GetOutboxAsync(id, NotificationChannel.SignalR)).Status == OutboxStatus.Failed;
        });

        var delivery = await System.GetDeliveryAsync(id, NotificationChannel.SignalR);
        Assert.Equal((DeliveryStatus.Failed, "PUBLISH_REJECTED"), (delivery.Status, delivery.LastErrorCode));
        await using var db = System.CreateDbContext();
        var failed = await db.FailedMessages.SingleAsync(Cancel);
        Assert.Equal((FailureSource.Publisher, 3, true), (failed.Source, failed.AttemptCount, failed.CanReplay));
    }

    [Fact]
    public async Task Scenario_A_while_RabbitMQ_is_unavailable_messages_wait_without_using_up_attempts()
    {
        var id = await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);
        var disconnected = System.CreatePublisher(null, ("RabbitMq:Port", "1"));

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(DispatchResult.Nothing, await TestSystem.DispatchAsync(disconnected));
        }

        var waiting = await System.GetOutboxAsync(id, NotificationChannel.SignalR);
        Assert.Equal((OutboxStatus.Pending, 0), (waiting.Status, waiting.AttemptCount));

        Assert.Equal(1, (await TestSystem.DispatchAsync(System.CreatePublisher())).Published);
    }

    [Fact]
    public async Task The_publisher_recovers_when_its_connection_is_closed()
    {
        var publisher = System.CreatePublisher();
        await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);
        Assert.Equal(1, (await TestSystem.DispatchAsync(publisher)).Published);

        await System.DropRabbitConnectionsAsync();
        await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);

        await TestSystem.Eventually(async () => (await TestSystem.DispatchAsync(publisher)).Published == 1);
    }

    [Fact]
    public async Task Scenario_C_a_crash_after_publishing_publishes_the_same_message_id_again()
    {
        var id = await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);
        var crashing = System.CreatePublisher(
            services => services.Replace(ServiceDescriptor.Singleton<IFaultInjector>(new SimulatedCrash(FaultPoint.OutboxAfterPublish))),
            ("Outbox:LockDurationSeconds", "2"), ("Outbox:PublisherConfirmationTimeoutSeconds", "1"));

        await Assert.ThrowsAsync<SimulatedCrash.CrashException>(() => TestSystem.DispatchAsync(crashing, "crashed"));
        Assert.Equal(OutboxStatus.Processing, (await System.GetOutboxAsync(id, NotificationChannel.SignalR)).Status);

        var healthy = System.CreatePublisher();
        await TestSystem.Eventually(async () => (await TestSystem.DispatchAsync(healthy, "healthy")).Published == 1);

        // Both copies are in the queue with one identity. A consumer delivers only the first.
        var channel = await System.OpenChannelAsync();
        var queue = TestSystem.QueueName(NotificationChannel.SignalR);
        Assert.Equal(2u, await channel.MessageCountAsync(queue, Cancel));
        var (_, handler) = await System.StartRecordingConsumerAsync();
        await System.WaitForStatusAsync(id, NotificationChannel.SignalR, DeliveryStatus.Dispatched);
        await TestSystem.Eventually(async () => await channel.MessageCountAsync(queue, Cancel) == 0);
        await Task.Delay(500, Cancel);
        Assert.Single(handler.Deliveries);
    }

    [Fact]
    public async Task A_full_queue_keeps_the_backlog_in_the_outbox_where_it_can_age()
    {
        for (var i = 0; i < 5; i++)
        {
            await System.CreateNotificationAsync("LikeReceived", "user-1", SignalR);
        }

        var fcm = await System.CreateNotificationAsync("LikeReceived", "user-1", Fcm);
        var publisher = System.CreatePublisher(null, ("Outbox:MaximumQueueDepth", "2"), ("Outbox:BatchSize", "2"));
        Assert.Equal(2, (await TestSystem.DispatchAsync(publisher)).Published);

        var channel = await System.OpenChannelAsync();
        await TestSystem.Eventually(async () => await channel.MessageCountAsync(TestSystem.QueueName(NotificationChannel.SignalR), Cancel) == 2);
        await TestSystem.DispatchAsync(publisher);

        // SignalR's queue is full, FCM's is not.
        Assert.Equal(2u, await channel.MessageCountAsync(TestSystem.QueueName(NotificationChannel.SignalR), Cancel));
        Assert.Equal(OutboxStatus.Published, (await System.GetOutboxAsync(fcm, NotificationChannel.FCM)).Status);
    }

    private sealed class RejectingPublisher : IMessagePublisher
    {
        public Task<PublishResult> PublishAsync(
            Contracts.Messaging.NotificationDeliveryMessage message, string? traceParent, CancellationToken cancellationToken) =>
            Task.FromResult(new PublishResult(PublishOutcome.Rejected, "Simulated"));

        public Task<NotificationChannel> GetAcceptingChannelsAsync(int maximumQueueDepth, CancellationToken cancellationToken) =>
            Task.FromResult(NotificationChannel.SignalR | NotificationChannel.FCM);
    }
}
