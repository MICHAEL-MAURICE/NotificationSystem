using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Common;
using NotificationSystem.Application.Ranking;
using NotificationSystem.Contracts.Api;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Messaging;
using NotificationSystem.Domain.Notifications;

namespace NotificationSystem.Application.Operations;

public sealed record GetNotificationDeliveriesQuery(Guid NotificationId);
public sealed record GetOutboxQuery(string? Status, string? Channel, int Take);
public sealed record GetFailedMessagesQuery(bool IncludeReplayed, string? Cursor, int PageSize);

/// <summary>Read-only views for administrators.</summary>
public sealed class OperationsQueryHandler(
    INotificationDbContext db, IOptionsMonitor<NotificationRankingOptions> ranking, TimeProvider clock) :
    IQueryHandler<GetNotificationDeliveriesQuery, NotificationDeliveriesResponse>,
    IQueryHandler<GetOutboxQuery, IReadOnlyList<OutboxMessageResponse>>,
    IQueryHandler<GetFailedMessagesQuery, CursorPage<FailedMessageResponse>>
{
    /// <summary>The number of deliveries returned for one notification. The overall status always covers all of them.</summary>
    private const int MaximumDeliveries = 200;

    public async Task<NotificationDeliveriesResponse> HandleAsync(GetNotificationDeliveriesQuery query, CancellationToken cancellationToken)
    {
        var notification = await db.NotificationMessages.AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == query.NotificationId, cancellationToken)
            ?? throw new NotFoundException("The notification does not exist.");

        var all = db.NotificationDeliveries.AsNoTracking().Where(row => row.NotificationId == query.NotificationId);
        var latestStatuses = await all
            .Where(row => !all.Any(newer => newer.NotificationRecipientId == row.NotificationRecipientId
                && newer.Channel == row.Channel && newer.Sequence > row.Sequence))
            .Select(row => row.Status).Distinct().ToListAsync(cancellationToken);

        var deliveries = await all.OrderBy(row => row.UserId).ThenBy(row => row.Channel).ThenBy(row => row.Sequence)
            .Take(MaximumDeliveries).ToListAsync(cancellationToken);
        var ids = deliveries.Select(row => row.Id).ToList();

        var outbox = await db.OutboxMessages.AsNoTracking().Where(row => ids.Contains(row.NotificationDeliveryId))
            .ToDictionaryAsync(row => row.NotificationDeliveryId, cancellationToken);
        var devices = (await db.NotificationDeviceDeliveries.AsNoTracking().Where(row => ids.Contains(row.NotificationDeliveryId))
            .ToListAsync(cancellationToken)).ToLookup(row => row.NotificationDeliveryId);
        var attempts = (await db.NotificationDeliveryAttempts.AsNoTracking().Where(row => ids.Contains(row.NotificationDeliveryId))
            .OrderBy(row => row.StartedAtUtc).ToListAsync(cancellationToken)).ToLookup(row => row.NotificationDeliveryId);

        return new NotificationDeliveriesResponse(
            notification.Id, notification.NotificationTypeName, notification.BaseRankingScore, notification.CorrelationId,
            notification.CreatedAtUtc, OverallStatusCalculator.Calculate(latestStatuses).ToString(),
            [.. deliveries.Select(row => new DeliveryResponse(
                row.Id, row.UserId, row.Channel.ToString(), row.Sequence, row.Status.ToString(), row.AttemptCount, row.CreatedAtUtc,
                row.CompletedAtUtc, row.LastErrorCode, row.LastError,
                outbox.TryGetValue(row.Id, out var message)
                    ? new OutboxSummary(message.Id, message.Status.ToString(), message.AttemptCount, message.PublishedAtUtc,
                        message.PublishedRankingScore, message.PublishedPriority)
                    : null,
                [.. devices[row.Id].Select(device => new DeviceDeliveryResponse(
                    device.DeviceId, device.Status.ToString(), device.AttemptCount, device.ProviderMessageId, device.LastErrorCode))],
                [.. attempts[row.Id].Select(attempt => new DeliveryAttemptResponse(
                    attempt.AttemptNumber, attempt.DeviceId, attempt.Status.ToString(), attempt.StartedAtUtc, attempt.CompletedAtUtc,
                    attempt.ProviderMessageId, attempt.ErrorCode, attempt.ErrorMessage))]))]);
    }

    /// <summary>Newest first. The effective score shown is calculated now; it is not stored anywhere.</summary>
    public async Task<IReadOnlyList<OutboxMessageResponse>> HandleAsync(GetOutboxQuery query, CancellationToken cancellationToken)
    {
        var rows = db.OutboxMessages.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            if (!Enum.TryParse<OutboxStatus>(query.Status, ignoreCase: true, out var status) || !Enum.IsDefined(status))
            {
                throw new RequestValidationException("status", $"Use one of: {string.Join(", ", Enum.GetNames<OutboxStatus>())}.");
            }

            rows = rows.Where(row => row.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(query.Channel))
        {
            if (!ChannelNames.TryParse(query.Channel, out var channel))
            {
                throw new RequestValidationException("channel", "Use SignalR or FCM.");
            }

            rows = rows.Where(row => row.Channel == channel);
        }

        // Ids are sequential, so this reads the end of the clustered index instead of sorting the table.
        var page = await rows.OrderByDescending(row => row.Id).Take(Math.Clamp(query.Take, 1, 200)).ToListAsync(cancellationToken);
        var policy = ranking.CurrentValue.ToPolicy();
        var now = clock.GetUtcNow().UtcDateTime;

        return
        [
            .. page.Select(row => new OutboxMessageResponse(
                row.Id, row.NotificationId, row.NotificationDeliveryId, row.Channel.ToString(), row.Status.ToString(), row.BaseRankingScore,
                row.PublishedRankingScore ?? policy.CalculateEffectiveScore(row.BaseRankingScore, row.CreatedAtUtc, now),
                row.AttemptCount, row.CreatedAtUtc, row.AvailableAtUtc, row.PublishedAtUtc, row.PublishedPriority, row.LockOwner,
                row.LockedUntilUtc, row.LastError)),
        ];
    }

    public async Task<CursorPage<FailedMessageResponse>> HandleAsync(GetFailedMessagesQuery query, CancellationToken cancellationToken)
    {
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        var rows = db.FailedMessages.AsNoTracking().Where(row => query.IncludeReplayed || row.ReplayedAtUtc == null);
        if (KeysetCursor.Decode(query.Cursor) is { } cursor)
        {
            rows = rows.Where(row => row.FailedAtUtc < cursor.CreatedAtUtc
                || (row.FailedAtUtc == cursor.CreatedAtUtc && row.Id.CompareTo(cursor.Id) < 0));
        }

        var page = await rows.OrderByDescending(row => row.FailedAtUtc).ThenByDescending(row => row.Id)
            .Take(pageSize + 1).ToListAsync(cancellationToken);
        var hasMore = page.Count > pageSize;
        var items = page.Take(pageSize).Select(row => new FailedMessageResponse(
            row.Id, row.MessageId, row.NotificationDeliveryId, row.Source.ToString(), row.Category.ToString(), row.Channel.ToString(),
            row.ErrorCode, row.Error, row.AttemptCount, row.FailedAtUtc, row.ReplayedAtUtc, row.ReplayedBy, row.CanReplay, row.Payload)).ToList();

        return new CursorPage<FailedMessageResponse>(
            items, hasMore ? new KeysetCursor(items[^1].FailedAtUtc, items[^1].Id).Encode() : null);
    }
}
