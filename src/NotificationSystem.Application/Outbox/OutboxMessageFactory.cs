using NotificationSystem.Contracts.Messaging;
using NotificationSystem.Domain.Messaging;
using NotificationSystem.Domain.Notifications;

namespace NotificationSystem.Application.Outbox;

public static class OutboxMessageFactory
{
    /// <param name="traceParent">Links the publisher's and consumer's spans to the request that caused them.</param>
    public static OutboxMessage Create(
        Guid messageId, NotificationMessage notification, NotificationDelivery delivery, string? traceParent, DateTime nowUtc)
    {
        var payload = new NotificationDeliveryMessage
        {
            MessageId = messageId,
            NotificationId = notification.Id,
            DeliveryId = delivery.Id,
            RecipientId = delivery.UserId,
            Channel = delivery.Channel.ToString(),
            NotificationType = notification.NotificationTypeName,
            BaseRankingScore = notification.BaseRankingScore,
            CreatedAtUtc = delivery.CreatedAtUtc,
            CorrelationId = notification.CorrelationId,
            SchemaVersion = NotificationDeliveryMessage.CurrentSchemaVersion,
        };

        return OutboxMessage.Create(
            messageId, notification.Id, delivery.Id, NotificationDeliveryMessage.MessageType, delivery.Channel,
            MessageSerializer.Serialize(payload), notification.BaseRankingScore, notification.CorrelationId, traceParent, nowUtc);
    }
}
