using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Operations;
using NotificationSystem.Contracts.Api;
using NotificationSystem.Infrastructure.Security;

namespace NotificationSystem.API.Controllers;

/// <summary>Investigating and repairing deliveries. Requires the admin role.</summary>
[Route("api/admin")]
[Authorize(Policies.Admin)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public sealed class AdminOperationsController : ApiController
{
    /// <summary>Shows everything known about one notification: deliveries, publishing state, devices and attempts.</summary>
    [HttpGet("notifications/{id:guid}/deliveries")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<NotificationDeliveriesResponse> GetDeliveries(
        Guid id, [FromServices] IQueryHandler<GetNotificationDeliveriesQuery, NotificationDeliveriesResponse> handler,
        CancellationToken cancellationToken) =>
        handler.HandleAsync(new GetNotificationDeliveriesQuery(id), cancellationToken);

    /// <summary>Deliberately sends again on the same channel, as a new delivery with a new identity.</summary>
    [HttpPost("notifications/{id:guid}/deliveries/{deliveryId:guid}/redeliver")]
    [ProducesResponseType<RedeliverResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Redeliver(
        Guid id, Guid deliveryId, [FromServices] ICommandHandler<RedeliverCommand, RedeliverResponse> handler,
        CancellationToken cancellationToken) =>
        Accepted(await handler.HandleAsync(new RedeliverCommand(id, deliveryId, UserId), cancellationToken));

    /// <summary>Lists outbox messages, newest first, with their current effective ranking score.</summary>
    /// <param name="status">Pending, Processing, Published, RetryScheduled or Failed.</param>
    /// <param name="channel">SignalR or FCM.</param>
    /// <param name="take">1 to 200.</param>
    [HttpGet("outbox")]
    public Task<IReadOnlyList<OutboxMessageResponse>> GetOutbox(
        [FromServices] IQueryHandler<GetOutboxQuery, IReadOnlyList<OutboxMessageResponse>> handler, CancellationToken cancellationToken,
        [FromQuery] string? status = null, [FromQuery] string? channel = null, [FromQuery] int take = 50) =>
        handler.HandleAsync(new GetOutboxQuery(status, channel, take), cancellationToken);

    /// <summary>Lists messages that failed permanently, newest first.</summary>
    [HttpGet("failed-messages")]
    public Task<CursorPage<FailedMessageResponse>> GetFailedMessages(
        [FromServices] IQueryHandler<GetFailedMessagesQuery, CursorPage<FailedMessageResponse>> handler, CancellationToken cancellationToken,
        [FromQuery] bool includeReplayed = false, [FromQuery] string? cursor = null, [FromQuery] int pageSize = 50) =>
        handler.HandleAsync(new GetFailedMessagesQuery(includeReplayed, cursor, pageSize), cancellationToken);

    /// <summary>Tries a failed message again, keeping its message and delivery identifiers.</summary>
    [HttpPost("failed-messages/{id:guid}/replay")]
    [ProducesResponseType<ReplayResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Replay(
        Guid id, [FromServices] ICommandHandler<ReplayFailedMessageCommand, ReplayResponse> handler, CancellationToken cancellationToken) =>
        Accepted(await handler.HandleAsync(new ReplayFailedMessageCommand(id, UserId), cancellationToken));
}
