global using Xunit;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Notifications;

namespace NotificationSystem.UnitTests;

internal static class TestData
{
    public static readonly DateTime Now = new(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);

    public static NotificationType Type(int score = 50, NotificationChannel channels = NotificationChannel.SignalR | NotificationChannel.FCM) =>
        NotificationType.Create(Guid.NewGuid(), "CommentCreated", "Description", channels, score, Now);

    public static NotificationTemplate Template(
        NotificationChannel channel = NotificationChannel.SignalR, string language = "en", string title = "New comment",
        string body = "{SenderName} commented on your post: {PostTitle}", int version = 1, params string[] required) =>
        NotificationTemplate.Create(Guid.NewGuid(), Guid.NewGuid(), channel, language, title, body, required, version, Now);

    public static NotificationMessage Notification(NotificationType? type = null, params NotificationChannel[] channels)
    {
        var notification = NotificationMessage.Create(Guid.NewGuid(), type ?? Type(), "en", "correlation", "producer", null, null, Now);
        foreach (var channel in channels)
        {
            notification.AddContent(Template(channel), "Title", "Body");
        }

        return notification;
    }

    public static NotificationDelivery Delivery(NotificationChannel channel = NotificationChannel.SignalR) =>
        Notification(null, channel).AddRecipient("user-1", Guid.NewGuid).Deliveries.Single();
}
