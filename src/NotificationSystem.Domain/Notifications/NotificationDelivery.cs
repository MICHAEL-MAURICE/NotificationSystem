using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Configuration;

namespace NotificationSystem.Domain.Notifications;

/// <summary>The delivery of one notification to one recipient through one channel.</summary>
public sealed class NotificationDelivery
{
    private NotificationDelivery() { }

    internal NotificationDelivery(
        Guid id, Guid notificationId, Guid notificationRecipientId, string userId, NotificationChannel channel, int sequence, DateTime nowUtc)
    {
        Id = id;
        NotificationId = notificationId;
        NotificationRecipientId = notificationRecipientId;
        UserId = userId;
        Channel = channel;
        Sequence = sequence;
        CreatedAtUtc = nowUtc;
    }

    public Guid Id { get; private set; }
    public Guid NotificationId { get; private set; }
    public Guid NotificationRecipientId { get; private set; }
    public string UserId { get; private set; } = null!;
    public NotificationChannel Channel { get; private set; }

    /// <summary>1 for the original delivery; higher for each redelivery an administrator explicitly requested.</summary>
    public int Sequence { get; private set; }

    public DeliveryStatus Status { get; private set; } = DeliveryStatus.Pending;
    public int AttemptCount { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? LastAttemptAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }
    public string? LastErrorCode { get; private set; }
    public string? LastError { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    public void BeginAttempt(DateTime nowUtc)
    {
        TransitionTo(DeliveryStatus.Processing);
        AttemptCount++;
        LastAttemptAtUtc = nowUtc;
    }

    public void Succeed(DeliveryStatus status, DateTime nowUtc, string? note = null)
    {
        if (!status.IsSuccessful())
        {
            throw new DomainException($"{status} is not a successful status.");
        }

        TransitionTo(status);
        CompletedAtUtc = nowUtc;
        SetError(null, note);
    }

    public void ScheduleRetry(string errorCode, string? error)
    {
        TransitionTo(DeliveryStatus.RetryScheduled);
        SetError(errorCode, error);
    }

    public void Fail(string errorCode, string? error, DateTime nowUtc)
    {
        TransitionTo(DeliveryStatus.Failed);
        CompletedAtUtc = nowUtc;
        SetError(errorCode, error);
    }

    /// <summary>Makes a failed delivery eligible again under the same identity.</summary>
    public void ResetForReplay()
    {
        TransitionTo(DeliveryStatus.Pending);
        CompletedAtUtc = null;
    }

    private void TransitionTo(DeliveryStatus next)
    {
        if (!Status.CanTransitionTo(next))
        {
            throw new DomainException($"A delivery cannot change from {Status} to {next}.");
        }

        Status = next;
    }

    private void SetError(string? code, string? error)
    {
        LastErrorCode = code;
        LastError = Truncation.Error(error);
    }
}
