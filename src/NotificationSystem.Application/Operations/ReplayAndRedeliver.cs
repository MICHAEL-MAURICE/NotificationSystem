using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Common;
using NotificationSystem.Application.Outbox;
using NotificationSystem.Contracts.Api;
using NotificationSystem.Contracts.Messaging;
using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Messaging;
using NotificationSystem.Domain.Notifications;

namespace NotificationSystem.Application.Operations;

public sealed record ReplayFailedMessageCommand(Guid FailedMessageId, string RequestedBy);

public sealed record RedeliverCommand(Guid NotificationId, Guid DeliveryId, string RequestedBy);

/// <summary>
/// Two different operator actions. A <b>replay</b> finishes the original delivery: same message and delivery
/// identifiers, and devices that already accepted are skipped. A <b>redelivery</b> deliberately sends again: new
/// identifiers, so the idempotency check does not apply.
/// </summary>
public sealed class ReplayHandler(INotificationDbContext db, TimeProvider clock, ILogger<ReplayHandler> logger) :
    ICommandHandler<ReplayFailedMessageCommand, ReplayResponse>,
    ICommandHandler<RedeliverCommand, RedeliverResponse>
{
    public async Task<ReplayResponse> HandleAsync(ReplayFailedMessageCommand command, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var failed = await db.FailedMessages.SingleOrDefaultAsync(row => row.Id == command.FailedMessageId, cancellationToken)
            ?? throw new NotFoundException("The failed message does not exist.");
        if (!failed.CanReplay)
        {
            throw new ConflictException(failed.ReplayedAtUtc is not null
                ? "The message has already been replayed."
                : "This message cannot be replayed because it has no valid delivery.");
        }

        var messageId = failed.MessageId!.Value;
        var delivery = await db.NotificationDeliveries.SingleOrDefaultAsync(row => row.Id == failed.NotificationDeliveryId, cancellationToken);
        if (delivery?.Status != DeliveryStatus.Failed)
        {
            throw new ConflictException("The delivery is no longer in a failed state.");
        }

        failed.MarkReplayed(command.RequestedBy, now);
        delivery.ResetForReplay();

        foreach (var device in await db.NotificationDeviceDeliveries
            .Where(row => row.NotificationDeliveryId == delivery.Id).ToListAsync(cancellationToken))
        {
            device.ResetForReplay(now);
        }

        // Going back through the outbox keeps one publishing path. The row restarts its waiting time: otherwise an old
        // message would return with the maximum aged score and overtake today's urgent ones.
        var outbox = await db.OutboxMessages.SingleOrDefaultAsync(row => row.Id == messageId, cancellationToken);
        if (outbox is not null)
        {
            outbox.ResetForReplay(now);
        }
        else
        {
            // Retention may have removed the original row, so it is rebuilt under the same identifier.
            var payload = MessageSerializer.Deserialize(failed.Payload) with { EffectiveRankingScore = 0, BrokerPriority = 0 };
            db.OutboxMessages.Add(OutboxMessage.Create(
                messageId, payload.NotificationId, delivery.Id, NotificationDeliveryMessage.MessageType, failed.Channel,
                MessageSerializer.Serialize(payload), payload.BaseRankingScore, payload.CorrelationId, Activity.Current?.Id, now));
        }

        await db.SaveAtomicallyAsync(
            async ct => await db.ProcessedMessages
                .Where(row => row.MessageId == messageId && row.Status == ProcessedMessageStatus.Failed)
                .ExecuteUpdateAsync(
                    set => set.SetProperty(row => row.Status, ProcessedMessageStatus.RetryScheduled).SetProperty(row => row.AttemptCount, 0),
                    ct),
            cancellationToken);

        logger.LogInformation("Failed message {MessageId} replayed by {RequestedBy}", messageId, command.RequestedBy);
        return new ReplayResponse(messageId, delivery.Id);
    }

    public async Task<RedeliverResponse> HandleAsync(RedeliverCommand command, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var original = await db.NotificationDeliveries.AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == command.DeliveryId && row.NotificationId == command.NotificationId, cancellationToken)
            ?? throw new NotFoundException("The delivery does not exist.");
        var recipient = await db.NotificationRecipients.Include(row => row.Deliveries).Include(row => row.Notification)
            .SingleAsync(row => row.Id == original.NotificationRecipientId, cancellationToken);

        if (recipient.Deliveries.Any(row => row.Channel == original.Channel && !row.Status.IsTerminal()))
        {
            throw new ConflictException("The channel still has a delivery in progress.");
        }

        var delivery = recipient.AddDelivery(SequentialGuid.Create(clock), original.Channel, now);
        db.NotificationDeliveries.Add(delivery);
        var message = OutboxMessageFactory.Create(SequentialGuid.Create(clock), recipient.Notification, delivery, Activity.Current?.Id, now);
        db.OutboxMessages.Add(message);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (UniqueConstraintException)
        {
            throw new ConflictException("Another redelivery was requested at the same moment.");
        }

        logger.LogInformation("Delivery {DeliveryId} sent again as {NewDeliveryId} by {RequestedBy}",
            original.Id, delivery.Id, command.RequestedBy);
        return new RedeliverResponse(message.Id, delivery.Id, delivery.Sequence);
    }
}
