using System.ComponentModel.DataAnnotations;
using FirebaseAdmin.Messaging;
using NotificationSystem.Application.Delivery;
using NotificationSystem.Application.Outbox;
using NotificationSystem.Contracts.Messaging;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Messaging;
using NotificationSystem.Domain.Reliability;
using NotificationSystem.Infrastructure.Messaging;
using NotificationSystem.Infrastructure.Push;

namespace NotificationSystem.UnitTests;

public sealed class ReliabilityTests
{
    private static readonly BackoffPolicy Backoff = new(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60), MaximumAttempts: 5);

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 20)]
    [InlineData(4, 40)]
    [InlineData(5, 60)] // capped
    [InlineData(1000, 60)] // no overflow
    public void The_delay_doubles_and_jitter_covers_its_upper_half(int attempt, int fullDelaySeconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(fullDelaySeconds / 2.0), Backoff.GetDelay(attempt, random: 0));
        Assert.Equal(TimeSpan.FromSeconds(fullDelaySeconds * 0.75), Backoff.GetDelay(attempt, random: 0.5));
        Assert.InRange(Backoff.GetDelay(attempt), TimeSpan.FromSeconds(fullDelaySeconds / 2.0), TimeSpan.FromSeconds(fullDelaySeconds));
    }

    [Fact]
    public void Attempts_are_limited()
    {
        Assert.False(Backoff.IsExhausted(4));
        Assert.True(Backoff.IsExhausted(5));
    }

    public static TheoryData<ProcessedMessageStatus, int?, ClaimDecision> InboxStates => new()
    {
        { ProcessedMessageStatus.Succeeded, null, ClaimDecision.AlreadySucceeded },
        { ProcessedMessageStatus.Failed, null, ClaimDecision.AlreadyFailed },
        { ProcessedMessageStatus.RetryScheduled, null, ClaimDecision.Acquired },
        { ProcessedMessageStatus.Processing, 30, ClaimDecision.InProgress }, // the lease is still valid
        { ProcessedMessageStatus.Processing, 0, ClaimDecision.Acquired }, // the lease expires now
        { ProcessedMessageStatus.Processing, -1, ClaimDecision.Acquired }, // the owner crashed
    };

    [Theory]
    [MemberData(nameof(InboxStates))]
    public void Finding_a_message_id_is_not_proof_that_it_was_processed(
        ProcessedMessageStatus status, int? leaseSecondsLeft, ClaimDecision expected)
    {
        DateTime? lockedUntil = leaseSecondsLeft is { } seconds ? TestData.Now.AddSeconds(seconds) : null;

        Assert.Equal(expected, ProcessedMessage.Decide(status, lockedUntil, TestData.Now));
    }

    [Fact]
    public void A_valid_message_survives_a_round_trip()
    {
        var message = Message();

        Assert.Equal(message, MessageSerializer.Parse(MessageSerializer.SerializeToBytes(message), NotificationChannel.FCM));
    }

    [Fact]
    public void Messages_that_can_never_work_are_recognised()
    {
        AssertInvalid("not json"u8.ToArray());
        AssertInvalid("{}"u8.ToArray());
        AssertInvalid("null"u8.ToArray());
        AssertInvalid(MessageSerializer.SerializeToBytes(Message() with { MessageId = Guid.Empty }));
        AssertInvalid(MessageSerializer.SerializeToBytes(Message() with { SchemaVersion = 99 }));
        AssertInvalid(MessageSerializer.SerializeToBytes(Message() with { Channel = "SignalR" })); // wrong queue

        static void AssertInvalid(byte[] body) =>
            Assert.Throws<InvalidMessageContractException>(() => MessageSerializer.Parse(body, NotificationChannel.FCM));
    }

    [Fact]
    public void An_invalid_contract_cannot_be_replayed_and_a_message_is_replayed_once()
    {
        var invalid = Failed(FailureCategory.InvalidContract);
        var exhausted = Failed(FailureCategory.RetriesExhausted);

        Assert.False(invalid.CanReplay);
        Assert.True(exhausted.CanReplay);
        exhausted.MarkReplayed("admin", TestData.Now);
        Assert.False(exhausted.CanReplay);

        static FailedMessage Failed(FailureCategory category) => new(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), FailureSource.Consumer, category, NotificationChannel.FCM, "{}", "CODE", null, 1, TestData.Now);
    }

    [Theory]
    [InlineData(MessagingErrorCode.Unregistered, "", PushOutcome.InvalidToken)]
    [InlineData(MessagingErrorCode.SenderIdMismatch, "", PushOutcome.InvalidToken)]
    [InlineData(MessagingErrorCode.InvalidArgument, "The registration token is not a valid FCM registration token", PushOutcome.InvalidToken)]
    [InlineData(MessagingErrorCode.InvalidArgument, "Message is too big", PushOutcome.Permanent)]
    [InlineData(MessagingErrorCode.QuotaExceeded, "", PushOutcome.RateLimited)]
    [InlineData(MessagingErrorCode.Unavailable, "", PushOutcome.Transient)]
    [InlineData(MessagingErrorCode.Internal, "", PushOutcome.Transient)]
    [InlineData(null, "", PushOutcome.Transient)]
    public void Firebase_errors_are_classified(MessagingErrorCode? code, string message, PushOutcome expected) =>
        Assert.Equal(expected, FirebasePushProvider.Classify(code, message));

    [Theory]
    [InlineData(FcmTargetKind.RegistrationToken)]
    [InlineData(FcmTargetKind.InstallationId)]
    public void The_Firebase_message_carries_the_identifiers_used_for_deduplication(FcmTargetKind kind)
    {
        var content = new PushContent(Guid.NewGuid(), Guid.NewGuid(), "CommentCreated", "Title", "Body");

        var message = FirebasePushProvider.CreateMessage(content, new PushTarget(Guid.NewGuid(), "destination"), kind);

        Assert.Equal(content.NotificationId.ToString(), message.Data["notificationId"]);
        Assert.Equal(content.NotificationId.ToString(), message.Android.Notification.Tag);
        Assert.Equal(content.NotificationId.ToString(), message.Apns.Headers["apns-collapse-id"]);
#pragma warning disable CS0618
        Assert.Equal("destination", kind == FcmTargetKind.InstallationId ? message.Fid : message.Token);
#pragma warning restore CS0618
    }

    [Fact]
    public void A_device_token_does_not_appear_in_log_output() =>
        Assert.DoesNotContain("secret-token", new PushTarget(Guid.NewGuid(), "secret-token").ToString());

    [Fact]
    public void Leases_must_outlive_the_calls_they_protect()
    {
        Assert.NotEmpty(new OutboxOptions { LockDurationSeconds = 10, PublisherConfirmationTimeoutSeconds = 10 }.Validate(new ValidationContext(this)));
        Assert.NotEmpty(new DeliveryOptions { LeaseSeconds = 20, ProviderTimeoutSeconds = 20 }.Validate(new ValidationContext(this)));
        Assert.Empty(new OutboxOptions().Validate(new ValidationContext(this)));
        Assert.Empty(new DeliveryOptions().Validate(new ValidationContext(this)));
        Assert.Empty(new RabbitMqOptions().Validate(new ValidationContext(this)));
    }

    private static NotificationDeliveryMessage Message() => new()
    {
        MessageId = Guid.NewGuid(),
        NotificationId = Guid.NewGuid(),
        DeliveryId = Guid.NewGuid(),
        RecipientId = "user-1",
        Channel = "FCM",
        NotificationType = "CommentCreated",
        BaseRankingScore = 50,
        EffectiveRankingScore = 56,
        BrokerPriority = 1,
        CreatedAtUtc = TestData.Now,
        CorrelationId = "correlation",
        SchemaVersion = 1,
    };
}
