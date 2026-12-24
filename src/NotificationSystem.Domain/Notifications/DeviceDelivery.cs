using NotificationSystem.Domain.Common;

namespace NotificationSystem.Domain.Notifications;

public enum DeviceDeliveryStatus : byte
{
    Pending = 0,
    Accepted = 1,
    RetryScheduled = 2,
    Failed = 3,
    InvalidToken = 4,
}

/// <summary>
/// The current state of an FCM delivery for one device. A retry reads these rows and sends only to devices that are
/// still outstanding, so a device that already accepted the message is not sent it again.
/// </summary>
public sealed class NotificationDeviceDelivery
{
    private NotificationDeviceDelivery() { }

    public NotificationDeviceDelivery(Guid id, Guid notificationDeliveryId, Guid deviceId, DateTime nowUtc)
    {
        Id = id;
        NotificationDeliveryId = notificationDeliveryId;
        DeviceId = deviceId;
        UpdatedAtUtc = nowUtc;
    }

    public Guid Id { get; private set; }
    public Guid NotificationDeliveryId { get; private set; }
    public Guid DeviceId { get; private set; }
    public DeviceDeliveryStatus Status { get; private set; }
    public int AttemptCount { get; private set; }
    public string? ProviderMessageId { get; private set; }
    public string? LastErrorCode { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public bool IsOutstanding => Status is DeviceDeliveryStatus.Pending or DeviceDeliveryStatus.RetryScheduled;

    public void Record(DeviceDeliveryStatus status, string? providerMessageId, string? errorCode, DateTime nowUtc)
    {
        if (!IsOutstanding)
        {
            throw new DomainException($"The device delivery is already {Status}.");
        }

        Status = status;
        AttemptCount++;
        ProviderMessageId = providerMessageId;
        LastErrorCode = errorCode;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>Used by a replay. Accepted devices are left alone.</summary>
    public void ResetForReplay(DateTime nowUtc)
    {
        if (Status is DeviceDeliveryStatus.Failed or DeviceDeliveryStatus.InvalidToken)
        {
            Status = DeviceDeliveryStatus.Pending;
            UpdatedAtUtc = nowUtc;
        }
    }

    /// <summary>Closes a device that is still outstanding once the whole delivery has run out of attempts.</summary>
    public void GiveUp(DateTime nowUtc)
    {
        if (IsOutstanding)
        {
            Status = DeviceDeliveryStatus.Failed;
            UpdatedAtUtc = nowUtc;
        }
    }
}
