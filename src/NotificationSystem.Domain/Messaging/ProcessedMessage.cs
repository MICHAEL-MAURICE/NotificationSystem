namespace NotificationSystem.Domain.Messaging;

public enum ProcessedMessageStatus : byte
{
    Processing = 0,
    Succeeded = 1,
    Failed = 2,
    RetryScheduled = 3,
}

public enum ClaimDecision
{
    /// <summary>The caller owns the message and must process it.</summary>
    Acquired,

    /// <summary>Finished earlier. Acknowledge without delivering again.</summary>
    AlreadySucceeded,

    /// <summary>Reached a terminal failure earlier. Only a replay reopens it.</summary>
    AlreadyFailed,

    /// <summary>Another consumer holds a live lease. Try again later.</summary>
    InProgress,
}

/// <summary>
/// The idempotency record of one message for one consumer, unique on (MessageId, ConsumerName). The row's existence
/// proves only that somebody started; <see cref="Status"/> says whether the work finished.
/// </summary>
public sealed class ProcessedMessage
{
    private ProcessedMessage() { }

    public ProcessedMessage(
        Guid id, Guid messageId, string consumerName, Guid deliveryId, string lockOwner, DateTime nowUtc, DateTime lockedUntilUtc)
    {
        Id = id;
        MessageId = messageId;
        ConsumerName = consumerName;
        NotificationDeliveryId = deliveryId;
        LockOwner = lockOwner;
        Status = ProcessedMessageStatus.Processing;
        AttemptCount = 1;
        ProcessingStartedAtUtc = nowUtc;
        LockedUntilUtc = lockedUntilUtc;
    }

    public Guid Id { get; private set; }
    public Guid MessageId { get; private set; }
    public string ConsumerName { get; private set; } = null!;
    public Guid NotificationDeliveryId { get; private set; }
    public ProcessedMessageStatus Status { get; private set; }
    public int AttemptCount { get; private set; }
    public DateTime ProcessingStartedAtUtc { get; private set; }
    public DateTime? ProcessedAtUtc { get; private set; }

    /// <summary>A fencing token, new for each claim. Results are saved only while it still matches.</summary>
    public string? LockOwner { get; private set; }
    public DateTime? LockedUntilUtc { get; private set; }
    public string? LastError { get; private set; }

    /// <summary>
    /// Decides what a consumer that finds this row may do. <c>InboxStore</c> applies the same rule inside a single
    /// atomic UPDATE; this method interprets the row when that UPDATE did not match.
    /// </summary>
    public static ClaimDecision Decide(ProcessedMessageStatus status, DateTime? lockedUntilUtc, DateTime nowUtc) => status switch
    {
        ProcessedMessageStatus.Succeeded => ClaimDecision.AlreadySucceeded,
        ProcessedMessageStatus.Failed => ClaimDecision.AlreadyFailed,
        ProcessedMessageStatus.RetryScheduled => ClaimDecision.Acquired,
        ProcessedMessageStatus.Processing when lockedUntilUtc is null || lockedUntilUtc <= nowUtc => ClaimDecision.Acquired,
        _ => ClaimDecision.InProgress,
    };
}
