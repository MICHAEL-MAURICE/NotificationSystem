using NotificationSystem.Domain.Common;

namespace NotificationSystem.Domain.Notifications;

public enum AttemptStatus : byte
{
    Succeeded = 0,
    TransientFailure = 1,
    PermanentFailure = 2,
}

/// <summary>Append-only history. For FCM there is one row per device per attempt.</summary>
public sealed class NotificationDeliveryAttempt
{
    private NotificationDeliveryAttempt() { }

    public NotificationDeliveryAttempt(
        Guid id, Guid notificationDeliveryId, Guid? deviceId, int attemptNumber, DateTime startedAtUtc, DateTime completedAtUtc,
        AttemptStatus status, string? providerMessageId, string? errorCode, string? errorMessage)
    {
        Id = id;
        NotificationDeliveryId = notificationDeliveryId;
        DeviceId = deviceId;
        AttemptNumber = attemptNumber;
        StartedAtUtc = startedAtUtc;
        CompletedAtUtc = completedAtUtc;
        Status = status;
        ProviderMessageId = Truncation.To(providerMessageId, 256);
        ErrorCode = Truncation.To(errorCode, 100);
        ErrorMessage = Truncation.Error(errorMessage);
    }

    public Guid Id { get; private set; }
    public Guid NotificationDeliveryId { get; private set; }
    public Guid? DeviceId { get; private set; }
    public int AttemptNumber { get; private set; }
    public DateTime StartedAtUtc { get; private set; }
    public DateTime CompletedAtUtc { get; private set; }
    public AttemptStatus Status { get; private set; }
    public string? ProviderMessageId { get; private set; }
    public string? ErrorCode { get; private set; }
    public string? ErrorMessage { get; private set; }
}
