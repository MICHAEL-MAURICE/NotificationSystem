using Microsoft.AspNetCore.Mvc;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Devices;
using NotificationSystem.Contracts.Api;

namespace NotificationSystem.API.Controllers;

/// <summary>The signed-in user's devices for push notifications.</summary>
[Route("api/devices")]
public sealed class DevicesController : ApiController
{
    /// <summary>Registers or refreshes a device. Safe to call on every app start.</summary>
    [HttpPost]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public Task<DeviceResponse> Register(
        RegisterDeviceRequest request, [FromServices] ICommandHandler<RegisterDeviceCommand, DeviceResponse> handler,
        CancellationToken cancellationToken) =>
        handler.HandleAsync(new RegisterDeviceCommand(UserId, request), cancellationToken);

    /// <summary>Lists the caller's devices. Device tokens are never returned.</summary>
    [HttpGet]
    public Task<IReadOnlyList<DeviceResponse>> List(
        [FromServices] IQueryHandler<GetDevicesQuery, IReadOnlyList<DeviceResponse>> handler, CancellationToken cancellationToken) =>
        handler.HandleAsync(new GetDevicesQuery(UserId), cancellationToken);

    /// <summary>Stops push notifications to a device, for example at sign-out.</summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Remove(
        Guid id, [FromServices] ICommandHandler<RemoveDeviceCommand, bool> handler, CancellationToken cancellationToken)
    {
        await handler.HandleAsync(new RemoveDeviceCommand(UserId, id), cancellationToken);
        return NoContent();
    }
}
