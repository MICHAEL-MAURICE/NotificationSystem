using Microsoft.EntityFrameworkCore;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Common;
using NotificationSystem.Contracts.Api;

namespace NotificationSystem.Application.Notifications;

public sealed record MarkNotificationReadCommand(string UserId, Guid NotificationId);

/// <param name="UpToUtc">Leaves newer notifications unread, so one that arrives while the user clicks is not lost.</param>
public sealed record MarkAllReadCommand(string UserId, DateTime? UpToUtc);

public sealed class MarkAsReadHandler(INotificationDbContext db, TimeProvider clock) :
    ICommandHandler<MarkNotificationReadCommand, bool>,
    ICommandHandler<MarkAllReadCommand, MarkAllReadResponse>
{
    /// <returns>True when this call marked it as read, false when it already was. Safe to repeat.</returns>
    public async Task<bool> HandleAsync(MarkNotificationReadCommand command, CancellationToken cancellationToken)
    {
        var mine = db.NotificationRecipients.Where(recipient =>
            recipient.NotificationId == command.NotificationId && recipient.UserId == command.UserId);

        var now = clock.GetUtcNow().UtcDateTime;
        var updated = await mine.Where(recipient => !recipient.IsRead).ExecuteUpdateAsync(
            set => set.SetProperty(recipient => recipient.IsRead, true).SetProperty(recipient => recipient.ReadAtUtc, now),
            cancellationToken);

        if (updated == 0 && !await mine.AnyAsync(cancellationToken))
        {
            throw new NotFoundException("The notification does not exist.");
        }

        return updated > 0;
    }

    public async Task<MarkAllReadResponse> HandleAsync(MarkAllReadCommand command, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var upTo = command.UpToUtc ?? now;
        var updated = await db.NotificationRecipients
            .Where(recipient => recipient.UserId == command.UserId && !recipient.IsRead && recipient.CreatedAtUtc <= upTo)
            .ExecuteUpdateAsync(
                set => set.SetProperty(recipient => recipient.IsRead, true).SetProperty(recipient => recipient.ReadAtUtc, now),
                cancellationToken);
        return new MarkAllReadResponse(updated);
    }
}
