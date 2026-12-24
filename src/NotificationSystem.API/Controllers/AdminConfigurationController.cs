using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Configuration;
using NotificationSystem.Contracts.Api;
using NotificationSystem.Infrastructure.Security;

namespace NotificationSystem.API.Controllers;

/// <summary>Notification types, ranking scores and templates. Requires the admin role.</summary>
[Route("api/admin")]
[Authorize(Policies.Admin)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public sealed class AdminConfigurationController : ApiController
{
    /// <summary>Lists all notification types.</summary>
    [HttpGet("notification-types")]
    public Task<IReadOnlyList<NotificationTypeResponse>> GetTypes(
        [FromServices] IQueryHandler<GetNotificationTypesQuery, IReadOnlyList<NotificationTypeResponse>> handler,
        CancellationToken cancellationToken) =>
        handler.HandleAsync(new GetNotificationTypesQuery(), cancellationToken);

    /// <summary>Creates a notification type.</summary>
    [HttpPost("notification-types")]
    [ProducesResponseType<NotificationTypeResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateType(
        CreateNotificationTypeRequest request,
        [FromServices] ICommandHandler<CreateNotificationTypeCommand, NotificationTypeResponse> handler, CancellationToken cancellationToken) =>
        StatusCode(StatusCodes.Status201Created, await handler.HandleAsync(new CreateNotificationTypeCommand(request), cancellationToken));

    /// <summary>Changes the description, channels or active state.</summary>
    [HttpPut("notification-types/{id:guid}")]
    public Task<NotificationTypeResponse> UpdateType(
        Guid id, UpdateNotificationTypeRequest request,
        [FromServices] ICommandHandler<UpdateNotificationTypeCommand, NotificationTypeResponse> handler, CancellationToken cancellationToken) =>
        handler.HandleAsync(new UpdateNotificationTypeCommand(id, request), cancellationToken);

    /// <summary>Changes the base ranking score (0 to 100) of notifications created from now on.</summary>
    [HttpPut("notification-types/{id:guid}/ranking")]
    public Task<NotificationTypeResponse> UpdateRanking(
        Guid id, UpdateRankingRequest request,
        [FromServices] ICommandHandler<UpdateRankingCommand, NotificationTypeResponse> handler, CancellationToken cancellationToken) =>
        handler.HandleAsync(new UpdateRankingCommand(id, request, UserId), cancellationToken);

    /// <summary>Lists templates.</summary>
    [HttpGet("templates")]
    public Task<IReadOnlyList<TemplateResponse>> GetTemplates(
        [FromServices] IQueryHandler<GetTemplatesQuery, IReadOnlyList<TemplateResponse>> handler, CancellationToken cancellationToken,
        [FromQuery] string? notificationType = null, [FromQuery] bool includeInactive = false) =>
        handler.HandleAsync(new GetTemplatesQuery(notificationType, includeInactive), cancellationToken);

    /// <summary>Creates the first template for a type, channel and language.</summary>
    [HttpPost("templates")]
    [ProducesResponseType<TemplateResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateTemplate(
        CreateTemplateRequest request, [FromServices] ICommandHandler<CreateTemplateCommand, TemplateResponse> handler,
        CancellationToken cancellationToken) =>
        StatusCode(StatusCodes.Status201Created, await handler.HandleAsync(new CreateTemplateCommand(request), cancellationToken));

    /// <summary>Updates a template. Changed text is saved as a new version; the response contains its identifier.</summary>
    [HttpPut("templates/{id:guid}")]
    public Task<TemplateResponse> UpdateTemplate(
        Guid id, UpdateTemplateRequest request, [FromServices] ICommandHandler<UpdateTemplateCommand, TemplateResponse> handler,
        CancellationToken cancellationToken) =>
        handler.HandleAsync(new UpdateTemplateCommand(id, request), cancellationToken);
}
