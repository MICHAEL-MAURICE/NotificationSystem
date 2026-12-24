namespace NotificationSystem.Contracts.Realtime;

/// <summary>
/// Sent to browsers. <see cref="NotificationId"/> is the same identifier the REST API returns, and clients use it to
/// ignore repeated deliveries.
/// </summary>
public sealed record NotificationPush(
    Guid NotificationId, Guid DeliveryId, string Type, string Title, string Body, DateTime CreatedAtUtc);

public static class RealtimeContract
{
    public const string HubPath = "/hubs/notifications";
    public const string ReceiveNotification = "ReceiveNotification";
}
