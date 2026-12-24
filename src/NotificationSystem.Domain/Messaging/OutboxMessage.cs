using NotificationSystem.Domain.Configuration;

namespace NotificationSystem.Domain.Messaging;

/// <summary>Publishing state only. <see cref="Published"/> means RabbitMQ has the message, not that anything was delivered.</summary>
public enum OutboxStatus : byte
{
    Pending = 0,
    Processing = 1,
    Published = 2,
    RetryScheduled = 3,
    Failed = 4,
}

/// <summary>
/// A message that must be published, saved in the same transaction as the data it describes. After insertion the
/// publisher changes these rows with set-based SQL (see <c>OutboxStore</c>), not through the change tracker.
/// </summary>
public sealed class OutboxMessage
{
    private OutboxMessage() { }

    /// <summary>Also the RabbitMQ MessageId. It never changes, however often the message is published.</summary>
    public Guid Id { get; private set; }
    public Guid NotificationId { get; private set; }
    public Guid NotificationDeliveryId { get; private set; }
    public string MessageType { get; private set; } = null!;
    public NotificationChannel Channel { get; private set; }
    public string Payload { get; private set; } = null!;
    public int BaseRankingScore { get; private set; }
    public string CorrelationId { get; private set; } = null!;
    public string? TraceParent { get; private set; }

    /// <summary>When the message entered the outbox: the start of the waiting time used by aging.</summary>
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime AvailableAtUtc { get; private set; }
    public OutboxStatus Status { get; private set; }
    public int AttemptCount { get; private set; }
    public DateTime? LastAttemptAtUtc { get; private set; }
    public DateTime? PublishedAtUtc { get; private set; }
    public string? LastError { get; private set; }
    public string? LockOwner { get; private set; }
    public DateTime? LockedUntilUtc { get; private set; }

    /// <summary>Recorded once, at publishing time, for auditing. Never updated while the message waits.</summary>
    public int? PublishedRankingScore { get; private set; }
    public byte? PublishedPriority { get; private set; }

    public static OutboxMessage Create(
        Guid id, Guid notificationId, Guid deliveryId, string messageType, NotificationChannel channel, string payload,
        int baseRankingScore, string correlationId, string? traceParent, DateTime nowUtc) => new()
        {
            Id = id,
            NotificationId = notificationId,
            NotificationDeliveryId = deliveryId,
            MessageType = messageType,
            Channel = channel,
            Payload = payload,
            BaseRankingScore = baseRankingScore,
            CorrelationId = correlationId,
            TraceParent = traceParent,
            CreatedAtUtc = nowUtc,
            AvailableAtUtc = nowUtc,
        };

    /// <summary>Publishes the same logical message again. It keeps its identifier but restarts its waiting time.</summary>
    public void ResetForReplay(DateTime nowUtc)
    {
        CreatedAtUtc = nowUtc;
        Status = OutboxStatus.Pending;
        AttemptCount = 0;
        AvailableAtUtc = nowUtc;
        PublishedAtUtc = null;
        LastError = null;
        LockOwner = null;
        LockedUntilUtc = null;
        PublishedRankingScore = null;
        PublishedPriority = null;
    }
}
