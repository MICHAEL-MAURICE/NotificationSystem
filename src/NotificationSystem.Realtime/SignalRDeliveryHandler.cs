using Microsoft.AspNetCore.SignalR;
using NotificationSystem.Application.Delivery;
using NotificationSystem.Contracts.Realtime;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Notifications;

namespace NotificationSystem.Realtime;

/// <summary>
/// Hands a notification to SignalR for all of the user's connections.
/// </summary>
/// <remarks>
/// This class must run in the process that hosts the hub. An <c>IHubContext</c> knows only the connections of its own
/// process, unless a backplane links several of them. Success means "dispatched": SignalR reports neither whether the
/// user was connected nor whether a client received the message. The inbox covers both cases.
/// </remarks>
public sealed class SignalRDeliveryHandler(IHubContext<NotificationHub, INotificationClient> hub) : IChannelDeliveryHandler
{
    public NotificationChannel Channel => NotificationChannel.SignalR;

    public async Task<ChannelDeliveryResult> DeliverAsync(DeliveryContext context, CancellationToken cancellationToken)
    {
        await hub.Clients.User(context.UserId).ReceiveNotification(new NotificationPush(
            context.NotificationId, context.DeliveryId, context.NotificationType, context.Title, context.Body, context.CreatedAtUtc))
            .WaitAsync(cancellationToken);
        return ChannelDeliveryResult.Success(DeliveryStatus.Dispatched);
    }
}
