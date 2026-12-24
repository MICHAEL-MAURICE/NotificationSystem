using FluentValidation;
using Microsoft.EntityFrameworkCore;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Common;
using NotificationSystem.Contracts.Api;
using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Devices;

namespace NotificationSystem.Application.Devices;

public sealed record RegisterDeviceCommand(string UserId, RegisterDeviceRequest Request);
public sealed record GetDevicesQuery(string UserId);
public sealed record RemoveDeviceCommand(string UserId, Guid DeviceId);

public sealed class RegisterDeviceValidator : AbstractValidator<RegisterDeviceRequest>
{
    public RegisterDeviceValidator()
    {
        RuleFor(request => request.DeviceToken).NotEmpty().MaximumLength(4096);
        RuleFor(request => request.Platform).Must(value => Enum.GetNames<DevicePlatform>().Contains(value, StringComparer.OrdinalIgnoreCase))
            .WithMessage("Use Android, iOS or Web.");
    }
}

public sealed class DeviceHandler(INotificationDbContext db, IValidator<RegisterDeviceRequest> validator, TimeProvider clock) :
    ICommandHandler<RegisterDeviceCommand, DeviceResponse>,
    IQueryHandler<GetDevicesQuery, IReadOnlyList<DeviceResponse>>,
    ICommandHandler<RemoveDeviceCommand, bool>
{
    /// <summary>Safe to call on every app start: a known token is refreshed rather than duplicated.</summary>
    public async Task<DeviceResponse> HandleAsync(RegisterDeviceCommand command, CancellationToken cancellationToken)
    {
        await validator.EnsureValidAsync(command.Request, cancellationToken);
        var platform = Enum.Parse<DevicePlatform>(command.Request.Platform, ignoreCase: true);
        var now = clock.GetUtcNow().UtcDateTime;
        var hash = Device.Hash(command.Request.DeviceToken);

        var device = await db.Devices.SingleOrDefaultAsync(existing => existing.TokenHash == hash, cancellationToken);
        if (device is null)
        {
            device = Device.Register(SequentialGuid.Create(clock), command.UserId, command.Request.DeviceToken, platform, now);
            db.Devices.Add(device);
        }
        else
        {
            device.Reassign(command.UserId, platform, now);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (UniqueConstraintException)
        {
            throw new ConflictException("The device is being registered by another request. Try again.");
        }

        return ToResponse(device);
    }

    public async Task<IReadOnlyList<DeviceResponse>> HandleAsync(GetDevicesQuery query, CancellationToken cancellationToken)
    {
        var devices = await db.Devices.AsNoTracking().Where(device => device.UserId == query.UserId)
            .OrderByDescending(device => device.LastUpdatedAtUtc).ToListAsync(cancellationToken);
        return [.. devices.Select(ToResponse)];
    }

    /// <summary>Deactivates rather than deletes, because delivery history refers to the device.</summary>
    public async Task<bool> HandleAsync(RemoveDeviceCommand command, CancellationToken cancellationToken)
    {
        var device = await db.Devices.SingleOrDefaultAsync(
            device => device.Id == command.DeviceId && device.UserId == command.UserId, cancellationToken)
            ?? throw new NotFoundException("The device does not exist.");
        if (device.IsActive)
        {
            device.Deactivate("RemovedByUser", clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync(cancellationToken);
        }

        return true;
    }

    private static DeviceResponse ToResponse(Device device) => new(
        device.Id, device.Platform.ToString(), device.IsActive, device.RegisteredAtUtc, device.LastUpdatedAtUtc, device.DeactivationReason);
}
