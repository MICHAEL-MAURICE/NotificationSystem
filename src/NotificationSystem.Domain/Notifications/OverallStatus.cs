namespace NotificationSystem.Domain.Notifications;

public enum OverallNotificationStatus
{
    Pending,
    Processing,
    Completed,
    PartiallyCompleted,
    Failed,
}

/// <summary>
/// Derives the status of a whole notification from its deliveries. It is calculated when read rather than stored, so
/// two channels finishing at the same moment never compete to update a shared row.
/// </summary>
public static class OverallStatusCalculator
{
    /// <param name="deliveries">The latest delivery of each (recipient, channel) pair.</param>
    public static OverallNotificationStatus Calculate(IReadOnlyCollection<DeliveryStatus> deliveries)
    {
        if (deliveries.All(status => status is DeliveryStatus.Pending))
        {
            return OverallNotificationStatus.Pending;
        }

        if (deliveries.Any(status => !status.IsTerminal()))
        {
            return OverallNotificationStatus.Processing;
        }

        if (deliveries.All(status => status.IsSuccessful()))
        {
            return OverallNotificationStatus.Completed;
        }

        return deliveries.All(status => status is DeliveryStatus.Failed)
            ? OverallNotificationStatus.Failed
            : OverallNotificationStatus.PartiallyCompleted;
    }
}
