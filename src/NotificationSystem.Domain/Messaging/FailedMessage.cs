using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Configuration;

namespace NotificationSystem.Domain.Messaging;

public enum FailureSource : byte
{
    /// <summary>The outbox publisher gave up: the message never reached a queue.</summary>
    Publisher = 1,

    /// <summary>A consumer gave up. The broker copy is in the channel's dead-letter queue.</summary>
    Consumer = 2,
}

public enum FailureCategory : byte
{
    RetriesExhausted = 1,
    PermanentError = 2,
    InvalidContract = 3,
}

/// <summary>
/// A queryable record of a message in a terminal failure state. The DLQ keeps the broker's copy for alerting; this row
/// is what administrators inspect and replay, because a queue cannot be searched without consuming it.
/// </summary>
public sealed class FailedMessage
{
    private FailedMessage() { }

    public FailedMessage(
        Guid id, Guid? messageId, Guid? deliveryId, FailureSource source, FailureCategory category, NotificationChannel channel,
        string payload, string errorCode, string? error, int attemptCount, DateTime nowUtc)
    {
        Id = id;
        MessageId = messageId;
        NotificationDeliveryId = deliveryId;
        Source = source;
        Category = category;
        Channel = channel;
        Payload = Truncation.To(payload, MaximumPayloadLength)!;
        ErrorCode = Truncation.To(errorCode, 100)!;
        Error = Truncation.Error(error);
        AttemptCount = attemptCount;
        FailedAtUtc = nowUtc;
    }

    public const int MaximumPayloadLength = 8000;

    public Guid Id { get; private set; }

    /// <summary>Null when the message was so malformed that it had no usable identifier.</summary>
    public Guid? MessageId { get; private set; }
    public Guid? NotificationDeliveryId { get; private set; }
    public FailureSource Source { get; private set; }
    public FailureCategory Category { get; private set; }
    public NotificationChannel Channel { get; private set; }
    public string Payload { get; private set; } = null!;
    public string ErrorCode { get; private set; } = null!;
    public string? Error { get; private set; }
    public int AttemptCount { get; private set; }
    public DateTime FailedAtUtc { get; private set; }
    public DateTime? ReplayedAtUtc { get; private set; }
    public string? ReplayedBy { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    public bool CanReplay => ReplayedAtUtc is null && Category != FailureCategory.InvalidContract
        && MessageId is not null && NotificationDeliveryId is not null;

    public void MarkReplayed(string replayedBy, DateTime nowUtc)
    {
        if (!CanReplay)
        {
            throw new DomainException(ReplayedAtUtc is not null
                ? "The message has already been replayed."
                : "A message with an invalid contract cannot be replayed.");
        }

        ReplayedAtUtc = nowUtc;
        ReplayedBy = replayedBy;
    }
}
