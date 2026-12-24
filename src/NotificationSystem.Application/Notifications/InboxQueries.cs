using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Common;
using NotificationSystem.Contracts.Api;
using NotificationSystem.Domain.Notifications;

namespace NotificationSystem.Application.Notifications;

/// <param name="IsRead">Null returns both read and unread notifications.</param>
/// <param name="SinceUtc">Returns only notifications created at or after this time. Used after a reconnection.</param>
public sealed record GetInboxQuery(string UserId, bool? IsRead, DateTime? SinceUtc, string? Cursor, int PageSize);

public sealed record GetInboxItemQuery(string UserId, Guid NotificationId);

public sealed record GetUnreadCountQuery(string UserId);

/// <summary>Every query filters by the authenticated user, so another user's notification looks like a missing one.</summary>
public sealed class InboxQueryHandler(INotificationDbContext db) :
    IQueryHandler<GetInboxQuery, CursorPage<InboxItem>>,
    IQueryHandler<GetInboxItemQuery, InboxItem>,
    IQueryHandler<GetUnreadCountQuery, UnreadCountResponse>
{
    public const int MaximumPageSize = 100;

    // The in-app text is preferred; a push-only notification shows its push text.
    private static readonly Expression<Func<NotificationRecipient, InboxItem>> ToItem = recipient => new InboxItem(
        recipient.NotificationId,
        recipient.Notification.NotificationTypeName,
        recipient.Notification.Contents.OrderBy(content => content.Channel).Select(content => content.Title).First(),
        recipient.Notification.Contents.OrderBy(content => content.Channel).Select(content => content.Body).First(),
        recipient.IsRead,
        recipient.ReadAtUtc,
        recipient.CreatedAtUtc);

    public async Task<CursorPage<InboxItem>> HandleAsync(GetInboxQuery query, CancellationToken cancellationToken)
    {
        var pageSize = Math.Clamp(query.PageSize, 1, MaximumPageSize);
        var recipients = db.NotificationRecipients.AsNoTracking().Where(recipient => recipient.UserId == query.UserId);

        if (query.IsRead is { } isRead)
        {
            recipients = recipients.Where(recipient => recipient.IsRead == isRead);
        }

        if (query.SinceUtc is { } since)
        {
            recipients = recipients.Where(recipient => recipient.CreatedAtUtc >= since);
        }

        if (KeysetCursor.Decode(query.Cursor) is { } cursor)
        {
            recipients = recipients.Where(recipient => recipient.CreatedAtUtc < cursor.CreatedAtUtc
                || (recipient.CreatedAtUtc == cursor.CreatedAtUtc && recipient.NotificationId.CompareTo(cursor.Id) < 0));
        }

        var items = await recipients
            .OrderByDescending(recipient => recipient.CreatedAtUtc).ThenByDescending(recipient => recipient.NotificationId)
            .Take(pageSize + 1) // one extra row tells us whether another page exists
            .Select(ToItem)
            .ToListAsync(cancellationToken);

        if (items.Count <= pageSize)
        {
            return new CursorPage<InboxItem>(items, null);
        }

        items.RemoveAt(pageSize);
        return new CursorPage<InboxItem>(items, new KeysetCursor(items[^1].CreatedAtUtc, items[^1].Id).Encode());
    }

    public async Task<InboxItem> HandleAsync(GetInboxItemQuery query, CancellationToken cancellationToken) =>
        await db.NotificationRecipients.AsNoTracking()
            .Where(recipient => recipient.NotificationId == query.NotificationId && recipient.UserId == query.UserId)
            .Select(ToItem)
            .SingleOrDefaultAsync(cancellationToken)
        ?? throw new NotFoundException("The notification does not exist.");

    public async Task<UnreadCountResponse> HandleAsync(GetUnreadCountQuery query, CancellationToken cancellationToken) =>
        new(await db.NotificationRecipients.CountAsync(
            recipient => recipient.UserId == query.UserId && !recipient.IsRead, cancellationToken));
}
