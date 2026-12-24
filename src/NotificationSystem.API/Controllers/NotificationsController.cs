using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Notifications;
using NotificationSystem.Contracts.Api;
using NotificationSystem.Infrastructure.Security;

namespace NotificationSystem.API.Controllers;

/// <summary>Creating notifications, and the signed-in user's own inbox.</summary>
[Route("api/notifications")]
public sealed class NotificationsController : ApiController
{
    /// <summary>Accepts a notification for asynchronous delivery. Requires the producer or admin role.</summary>
    /// <remarks>
    /// The response means "stored", not "delivered". Send an Idempotency-Key to make retries safe: repeating the same
    /// request with the same key returns the original notification.
    ///
    ///     POST /api/notifications
    ///     Idempotency-Key: comment-8841
    ///     {
    ///       "notificationType": "CommentCreated",
    ///       "recipientIds": ["user-123"],
    ///       "channels": ["SignalR", "FCM"],
    ///       "language": "en",
    ///       "placeholders": { "SenderName": "Michael", "PostTitle": "Distributed Systems" }
    ///     }
    /// </remarks>
    [HttpPost]
    [Authorize(Policies.CreateNotifications)]
    [ProducesResponseType<CreateNotificationResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Create(
        [FromBody] CreateNotificationRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        [FromServices] ICommandHandler<CreateNotificationCommand, CreateNotificationResponse> handler,
        CancellationToken cancellationToken)
    {
        var response = await handler.HandleAsync(
            new CreateNotificationCommand(
                request, UserId, string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey, CorrelationIdMiddleware.Get(HttpContext)),
            cancellationToken);
        return Accepted(response);
    }

    /// <summary>Returns the caller's notifications, newest first.</summary>
    /// <param name="isRead">Leave out to get both read and unread notifications.</param>
    /// <param name="sinceUtc">Only notifications created at or after this time. Used to catch up after a disconnection.</param>
    /// <param name="cursor">The nextCursor of the previous page.</param>
    /// <param name="pageSize">1 to 100.</param>
    [HttpGet]
    public Task<CursorPage<InboxItem>> List(
        [FromServices] IQueryHandler<GetInboxQuery, CursorPage<InboxItem>> handler,
        CancellationToken cancellationToken,
        [FromQuery] bool? isRead = null, [FromQuery] DateTimeOffset? sinceUtc = null, [FromQuery] string? cursor = null,
        [FromQuery] int pageSize = 20) =>
        handler.HandleAsync(new GetInboxQuery(UserId, isRead, sinceUtc?.UtcDateTime, cursor, pageSize), cancellationToken);

    /// <summary>Returns one of the caller's notifications.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<InboxItem> Get(
        Guid id, [FromServices] IQueryHandler<GetInboxItemQuery, InboxItem> handler, CancellationToken cancellationToken) =>
        handler.HandleAsync(new GetInboxItemQuery(UserId, id), cancellationToken);

    /// <summary>Counts the caller's unread notifications.</summary>
    [HttpGet("unread-count")]
    public Task<UnreadCountResponse> UnreadCount(
        [FromServices] IQueryHandler<GetUnreadCountQuery, UnreadCountResponse> handler, CancellationToken cancellationToken) =>
        handler.HandleAsync(new GetUnreadCountQuery(UserId), cancellationToken);

    /// <summary>Marks one notification as read. Safe to repeat.</summary>
    [HttpPatch("{id:guid}/read")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> MarkRead(
        Guid id, [FromServices] ICommandHandler<MarkNotificationReadCommand, bool> handler, CancellationToken cancellationToken)
    {
        await handler.HandleAsync(new MarkNotificationReadCommand(UserId, id), cancellationToken);
        return NoContent();
    }

    /// <summary>Marks all of the caller's notifications as read.</summary>
    /// <param name="upToUtc">Leaves notifications created after this time unread.</param>
    [HttpPatch("read-all")]
    public Task<MarkAllReadResponse> MarkAllRead(
        [FromServices] ICommandHandler<MarkAllReadCommand, MarkAllReadResponse> handler, CancellationToken cancellationToken,
        [FromQuery] DateTimeOffset? upToUtc = null) =>
        handler.HandleAsync(new MarkAllReadCommand(UserId, upToUtc?.UtcDateTime), cancellationToken);
}
