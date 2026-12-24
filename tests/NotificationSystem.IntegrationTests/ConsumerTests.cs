using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Common;
using NotificationSystem.Application.Delivery;
using NotificationSystem.Application.Operations;
using NotificationSystem.Application.Outbox;
using NotificationSystem.Contracts.Api;
using NotificationSystem.Contracts.Messaging;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Messaging;
using NotificationSystem.Domain.Notifications;
using NotificationSystem.Infrastructure;
using NotificationSystem.Infrastructure.Persistence;
using NotificationSystem.Infrastructure.Push;
using RabbitMQ.Client;

namespace NotificationSystem.IntegrationTests;

/// <summary>Idempotency, acknowledgement, retry, dead-lettering and replay with real queues.</summary>
public sealed class ConsumerTests(Containers containers) : SystemTest(containers)
{
    [Fact]
    public async Task Duplicate_messages_are_delivered_once()
    {
        var id = await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);
        var (_, handler) = await System.StartRecordingConsumerAsync();
        var channel = await System.OpenChannelAsync();

        for (var i = 0; i < 10; i++)
        {
            await PublishCopyAsync(channel, id);
        }

        await System.WaitForStatusAsync(id, NotificationChannel.SignalR, DeliveryStatus.Dispatched);
        await WaitUntilIdleAsync(channel);
        Assert.Single(handler.Deliveries);
        await using var db = System.CreateDbContext();
        Assert.Equal(ProcessedMessageStatus.Succeeded, (await db.ProcessedMessages.SingleAsync(Cancel)).Status);
    }

    [Fact]
    public async Task Concurrent_consumers_cannot_claim_the_same_message()
    {
        var messageId = Guid.NewGuid();

        var claims = await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            await using var db = System.CreateDbContext();
            return await new InboxStore(db, TimeProvider.System).TryClaimAsync(
                messageId, "consumer", Guid.NewGuid(), DateTime.UtcNow, TimeSpan.FromMinutes(1), Cancel);
        }));

        Assert.Equal(1, claims.Count(claim => claim.Decision == ClaimDecision.Acquired));
        Assert.Equal(19, claims.Count(claim => claim.Decision == ClaimDecision.InProgress));
    }

    [Fact]
    public async Task An_expired_lease_is_taken_over_by_exactly_one_consumer_and_the_old_owner_is_fenced_off()
    {
        var messageId = Guid.NewGuid();
        var start = DateTime.UtcNow;
        async Task<InboxClaim> ClaimAsync(DateTime now)
        {
            await using var db = System.CreateDbContext();
            return await new InboxStore(db, TimeProvider.System).TryClaimAsync(
                messageId, "consumer", Guid.NewGuid(), now, TimeSpan.FromSeconds(30), Cancel);
        }

        var crashed = await ClaimAsync(start);
        Assert.Equal(ClaimDecision.InProgress, (await ClaimAsync(start.AddSeconds(29))).Decision);
        var takeovers = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => ClaimAsync(start.AddSeconds(30))));

        var winner = Assert.Single(takeovers, claim => claim.Decision == ClaimDecision.Acquired);
        Assert.Equal(2, winner.AttemptNumber);
        await using var context = System.CreateDbContext();
        var store = new InboxStore(context, TimeProvider.System);
        await Assert.ThrowsAsync<LeaseLostException>(() => store.CompleteAsync(crashed, ProcessedMessageStatus.Succeeded, null, start, Cancel));
        await store.CompleteAsync(winner, ProcessedMessageStatus.Succeeded, null, start, Cancel);
        Assert.Equal(ClaimDecision.AlreadySucceeded, (await ClaimAsync(start.AddHours(1))).Decision);
    }

    [Fact]
    public async Task A_message_stays_unacknowledged_until_its_result_is_stored()
    {
        var id = await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);
        var (_, handler) = await System.StartRecordingConsumerAsync(("Delivery:LeaseSeconds", "60"), ("Delivery:ProviderTimeoutSeconds", "50"));
        var release = new TaskCompletionSource();
        handler.OnDeliver = async (_, _) =>
        {
            await release.Task;
            return ChannelDeliveryResult.Success(DeliveryStatus.Dispatched);
        };
        var channel = await System.OpenChannelAsync();
        await PublishCopyAsync(channel, id);
        await TestSystem.Eventually(() => Task.FromResult(handler.Deliveries.Count == 1));

        // Losing the connection returns every unacknowledged message, so a redelivery proves that it was still open.
        await System.DropRabbitConnectionsAsync();
        release.SetResult();

        await System.WaitForStatusAsync(id, NotificationChannel.SignalR, DeliveryStatus.Dispatched);
        await WaitUntilIdleAsync(await System.OpenChannelAsync());
        Assert.Single(handler.Deliveries); // the redelivered copy was recognised as a duplicate
    }

    [Fact]
    public async Task A_transient_failure_is_retried_with_a_delay_and_then_succeeds()
    {
        var id = await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);
        var (_, handler) = await System.StartRecordingConsumerAsync();
        handler.OnDeliver = (context, _) => Task.FromResult(context.AttemptNumber < 3
            ? ChannelDeliveryResult.Transient("UNAVAILABLE", "Simulated")
            : ChannelDeliveryResult.Success(DeliveryStatus.Dispatched));
        await PublishCopyAsync(await System.OpenChannelAsync(), id);

        var delivery = await System.WaitForStatusAsync(id, NotificationChannel.SignalR, DeliveryStatus.Dispatched);

        Assert.Equal(3, delivery.AttemptCount);
        await using var db = System.CreateDbContext();
        var attempts = await db.NotificationDeliveryAttempts.OrderBy(row => row.AttemptNumber).ToListAsync(Cancel);
        Assert.Equal([AttemptStatus.TransientFailure, AttemptStatus.TransientFailure, AttemptStatus.Succeeded], attempts.Select(row => row.Status));
        Assert.True(attempts[1].StartedAtUtc - attempts[0].CompletedAtUtc >= TimeSpan.FromMilliseconds(100), "The retry did not wait.");
    }

    [Fact]
    public async Task Exhausted_retries_reach_the_dead_letter_queue_and_can_be_replayed_with_the_same_identity()
    {
        var id = await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);
        var publisher = System.CreatePublisher();
        await TestSystem.DispatchAsync(publisher);
        var (_, handler) = await System.StartRecordingConsumerAsync();
        handler.OnDeliver = (_, _) => Task.FromResult(ChannelDeliveryResult.Transient("UNAVAILABLE", "Simulated"));

        var failedDelivery = await System.WaitForStatusAsync(id, NotificationChannel.SignalR, DeliveryStatus.Failed);
        var channel = await System.OpenChannelAsync();
        await TestSystem.Eventually(async () => await channel.MessageCountAsync(TestSystem.DeadLetterQueueName(NotificationChannel.SignalR), Cancel) == 1);
        await using var db = System.CreateDbContext();
        var failed = await db.FailedMessages.AsNoTracking().SingleAsync(Cancel);
        Assert.Equal((FailureCategory.RetriesExhausted, 3), (failed.Category, failed.AttemptCount));

        handler.OnDeliver = (_, _) => Task.FromResult(ChannelDeliveryResult.Success(DeliveryStatus.Dispatched));
        var replay = await ReplayAsync(failed.Id);
        await Assert.ThrowsAsync<ConflictException>(() => ReplayAsync(failed.Id));
        await TestSystem.DispatchAsync(publisher);
        var delivered = await System.WaitForStatusAsync(id, NotificationChannel.SignalR, DeliveryStatus.Dispatched);

        Assert.Equal(failed.MessageId, replay.MessageId);
        Assert.Equal(failedDelivery.Id, delivered.Id);
        Assert.Equal(1, await db.OutboxMessages.CountAsync(Cancel));
        Assert.Equal(4, handler.Deliveries.Count);
        Assert.Single(handler.Deliveries.Select(delivery => delivery.DeliveryId).Distinct());
    }

    [Fact]
    public async Task A_replay_works_after_retention_removed_the_outbox_row()
    {
        var id = await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);
        var publisher = System.CreatePublisher();
        await TestSystem.DispatchAsync(publisher);
        var (_, handler) = await System.StartRecordingConsumerAsync();
        handler.OnDeliver = (_, _) => Task.FromResult(ChannelDeliveryResult.Permanent("REFUSED", "Simulated"));
        await System.WaitForStatusAsync(id, NotificationChannel.SignalR, DeliveryStatus.Failed);
        await using var db = System.CreateDbContext();
        await db.OutboxMessages.ExecuteDeleteAsync(Cancel);

        handler.OnDeliver = (_, _) => Task.FromResult(ChannelDeliveryResult.Success(DeliveryStatus.Dispatched));
        await ReplayAsync((await db.FailedMessages.SingleAsync(Cancel)).Id);
        await TestSystem.DispatchAsync(publisher);

        await System.WaitForStatusAsync(id, NotificationChannel.SignalR, DeliveryStatus.Dispatched);
    }

    [Fact]
    public async Task An_explicit_redelivery_is_sent_again_under_a_new_identity()
    {
        var id = await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);
        var publisher = System.CreatePublisher();
        await TestSystem.DispatchAsync(publisher);
        var (_, handler) = await System.StartRecordingConsumerAsync();
        var original = await System.WaitForStatusAsync(id, NotificationChannel.SignalR, DeliveryStatus.Dispatched);

        await using var scope = publisher.Services.CreateAsyncScope();
        var response = await scope.ServiceProvider.GetRequiredService<ICommandHandler<RedeliverCommand, RedeliverResponse>>()
            .HandleAsync(new RedeliverCommand(id, original.Id, "admin"), Cancel);
        await TestSystem.DispatchAsync(publisher);

        await TestSystem.Eventually(() => Task.FromResult(handler.Deliveries.Count == 2));
        Assert.Equal(2, response.Sequence);
        Assert.Equal([original.Id, response.DeliveryId], handler.Deliveries.Select(delivery => delivery.DeliveryId));
    }

    [Fact]
    public async Task An_invalid_message_goes_straight_to_the_dead_letter_queue_and_does_not_block_others()
    {
        var channel = await System.OpenChannelAsync();
        await channel.BasicPublishAsync("", TestSystem.QueueName(NotificationChannel.SignalR), "{\"broken\":"u8.ToArray(), Cancel);
        var id = await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);
        await PublishCopyAsync(channel, id);

        await System.StartRecordingConsumerAsync();

        await System.WaitForStatusAsync(id, NotificationChannel.SignalR, DeliveryStatus.Dispatched);
        await TestSystem.Eventually(async () => await channel.MessageCountAsync(TestSystem.DeadLetterQueueName(NotificationChannel.SignalR), Cancel) == 1);
        await using var db = System.CreateDbContext();
        var failed = await db.FailedMessages.SingleAsync(Cancel);
        Assert.Equal((FailureCategory.InvalidContract, false), (failed.Category, failed.CanReplay));
    }

    [Fact]
    public async Task Each_device_is_tracked_separately_and_only_the_failing_one_is_retried()
    {
        var good = await System.RegisterDeviceAsync("user-1", "good-token");
        var flaky = await System.RegisterDeviceAsync("user-1", "fake-flaky-token");
        var invalid = await System.RegisterDeviceAsync("user-1", "fake-invalid-token");
        var id = await System.CreateNotificationAsync("CommentCreated", "user-1", Fcm);
        await PublishCopyAsync(await System.OpenChannelAsync(), id, NotificationChannel.FCM);
        var worker = await System.StartFcmWorkerAsync();

        var delivery = await System.WaitForStatusAsync(id, NotificationChannel.FCM, DeliveryStatus.ProviderAccepted);

        await using var db = System.CreateDbContext();
        var devices = await db.NotificationDeviceDeliveries.ToDictionaryAsync(row => row.DeviceId, Cancel);
        Assert.Equal((DeviceDeliveryStatus.Accepted, 1), (devices[good].Status, devices[good].AttemptCount));
        Assert.Equal((DeviceDeliveryStatus.Accepted, 2), (devices[flaky].Status, devices[flaky].AttemptCount));
        Assert.Equal((DeviceDeliveryStatus.InvalidToken, 1), (devices[invalid].Status, devices[invalid].AttemptCount));
        Assert.Equal(2, delivery.AttemptCount);
        Assert.False((await db.Devices.SingleAsync(row => row.Id == invalid, Cancel)).IsActive);
        Assert.Single(worker.Services.GetRequiredService<FakeFcmControl>().Accepted, sent => sent.DeviceId == good);
    }

    [Fact]
    public async Task When_every_token_is_invalid_the_delivery_fails_and_without_devices_it_is_skipped()
    {
        await System.RegisterDeviceAsync("user-1", "fake-invalid-token");
        var failing = await System.CreateNotificationAsync("CommentCreated", "user-1", Fcm);
        var skipped = await System.CreateNotificationAsync("CommentCreated", "user-without-devices", Fcm);
        var channel = await System.OpenChannelAsync();
        await PublishCopyAsync(channel, failing, NotificationChannel.FCM);
        await PublishCopyAsync(channel, skipped, NotificationChannel.FCM);
        await System.StartFcmWorkerAsync();

        Assert.Equal("ALL_TOKENS_INVALID", (await System.WaitForStatusAsync(failing, NotificationChannel.FCM, DeliveryStatus.Failed)).LastErrorCode);
        await System.WaitForStatusAsync(skipped, NotificationChannel.FCM, DeliveryStatus.Skipped);
    }

    [Fact]
    public async Task Scenario_F_a_Firebase_outage_does_not_affect_SignalR()
    {
        await System.RegisterDeviceAsync("user-1", "token");
        var fcm = await System.StartFcmWorkerAsync(null, ("Delivery:MaximumAttempts", "20"));
        fcm.Services.GetRequiredService<FakeFcmControl>().Mode = FakeFcmMode.Outage;
        await System.StartRecordingConsumerAsync();
        var id = await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR, Fcm);
        await TestSystem.DispatchAsync(System.CreatePublisher());

        await System.WaitForStatusAsync(id, NotificationChannel.SignalR, DeliveryStatus.Dispatched);
        await System.WaitForStatusAsync(id, NotificationChannel.FCM, DeliveryStatus.RetryScheduled);

        fcm.Services.GetRequiredService<FakeFcmControl>().Mode = FakeFcmMode.Normal;
        await System.WaitForStatusAsync(id, NotificationChannel.FCM, DeliveryStatus.ProviderAccepted);
    }

    [Fact]
    public async Task Scenario_D_a_crash_before_delivery_is_retried_safely_and_sends_once()
    {
        await System.RegisterDeviceAsync("user-1", "token");
        var message = await CreateMessageAsync();
        var crashing = CreateCrashingWorker(FaultPoint.ConsumerAfterClaim);
        await Assert.ThrowsAsync<SimulatedCrash.CrashException>(() => ProcessAsync(crashing, message));

        var healthy = System.CreateFcmWorker(consume: false);
        Assert.Equal(ProcessingOutcome.Deferred, (await ProcessAsync(healthy, message)).Outcome); // the lease is still valid
        await Task.Delay(TimeSpan.FromSeconds(3.1), Cancel);
        var result = await ProcessAsync(healthy, message);

        Assert.Equal((ProcessingOutcome.Completed, 2), (result.Outcome, result.Attempt));
        Assert.Equal(1, Sent(crashing) + Sent(healthy));
    }

    [Fact]
    public async Task Scenario_E_a_crash_after_delivery_sends_twice_which_no_database_can_prevent()
    {
        await System.RegisterDeviceAsync("user-1", "token");
        var message = await CreateMessageAsync();
        var crashing = CreateCrashingWorker(FaultPoint.ConsumerAfterDelivery);
        await Assert.ThrowsAsync<SimulatedCrash.CrashException>(() => ProcessAsync(crashing, message));

        await Task.Delay(TimeSpan.FromSeconds(3.1), Cancel);
        var healthy = System.CreateFcmWorker(consume: false);
        await ProcessAsync(healthy, message);

        // The provider was called twice for one logical delivery. This is the documented limitation of at-least-once.
        Assert.Equal((1, 1), (Sent(crashing), Sent(healthy)));
        Assert.Equal(ProcessingOutcome.Duplicate, (await ProcessAsync(healthy, message)).Outcome);
    }

    [Fact]
    public async Task A_message_that_always_crashes_its_consumer_is_eventually_abandoned()
    {
        await System.RegisterDeviceAsync("user-1", "token");
        var message = await CreateMessageAsync();
        await using (var db = System.CreateDbContext())
        {
            var claim = await new InboxStore(db, TimeProvider.System).TryClaimAsync(
                message.MessageId, DeliveryProcessor.GetConsumerName(NotificationChannel.FCM), message.DeliveryId,
                DateTime.UtcNow.AddMinutes(-5), TimeSpan.FromSeconds(1), Cancel);
            await db.ProcessedMessages.ExecuteUpdateAsync(set => set.SetProperty(row => row.AttemptCount, 3), Cancel);
            Assert.Equal(ClaimDecision.Acquired, claim.Decision);
        }

        var worker = System.CreateFcmWorker(consume: false);
        Assert.Equal(ProcessingOutcome.DeadLetter, (await ProcessAsync(worker, message)).Outcome);
        Assert.Equal(0, Sent(worker));
    }

    [Fact]
    public async Task Retention_removes_only_old_rows()
    {
        var old = await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);
        var recent = await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);
        await using var db = System.CreateDbContext();
        await db.NotificationMessages.Where(row => row.Id == old)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.CreatedAtUtc, DateTime.UtcNow.AddDays(-91)), Cancel);
        var host = System.CreateHost((services, configuration) => services.AddRetention(configuration));
        await using var scope = host.Services.CreateAsyncScope();

        var removed = await scope.ServiceProvider.GetRequiredService<RetentionCleaner>().CleanAsync(Cancel);

        Assert.Equal(1, removed!["NotificationMessages"]);
        Assert.Equal(recent, (await db.NotificationMessages.AsNoTracking().SingleAsync(Cancel)).Id);
        Assert.Equal(recent, (await db.OutboxMessages.AsNoTracking().SingleAsync(Cancel)).NotificationId);
    }

    private IHost CreateCrashingWorker(FaultPoint point) => System.CreateFcmWorker(
        consume: false, services => services.Replace(ServiceDescriptor.Singleton<IFaultInjector>(new SimulatedCrash(point))));

    private static int Sent(IHost worker) => worker.Services.GetRequiredService<FakeFcmControl>().Accepted.Count;

    private async Task<NotificationDeliveryMessage> CreateMessageAsync()
    {
        var id = await System.CreateNotificationAsync("CommentCreated", "user-1", Fcm);
        return MessageSerializer.Deserialize((await System.GetOutboxAsync(id, NotificationChannel.FCM)).Payload);
    }

    private static async Task<ProcessingResult> ProcessAsync(IHost worker, NotificationDeliveryMessage message)
    {
        await using var scope = worker.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DeliveryProcessor>().ProcessAsync(message, Cancel);
    }

    private async Task<ReplayResponse> ReplayAsync(Guid failedMessageId)
    {
        var host = System.CreateHost((_, _) => { });
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ICommandHandler<ReplayFailedMessageCommand, ReplayResponse>>()
            .HandleAsync(new ReplayFailedMessageCommand(failedMessageId, "admin"), Cancel);
    }

    /// <summary>Publishes the outbox payload directly, which imitates a duplicate from the publisher.</summary>
    private async Task PublishCopyAsync(IChannel channel, Guid notificationId, NotificationChannel target = NotificationChannel.SignalR)
    {
        var payload = Encoding.UTF8.GetBytes((await System.GetOutboxAsync(notificationId, target)).Payload);
        await channel.BasicPublishAsync("", TestSystem.QueueName(target), payload, Cancel);
    }

    private async Task WaitUntilIdleAsync(IChannel channel)
    {
        await TestSystem.Eventually(async () => await channel.MessageCountAsync(TestSystem.QueueName(NotificationChannel.SignalR), Cancel) == 0);
        await Task.Delay(500, Cancel);
    }
}
