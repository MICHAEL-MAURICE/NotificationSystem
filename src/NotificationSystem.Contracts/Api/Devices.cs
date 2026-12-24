namespace NotificationSystem.Contracts.Api;

public sealed record RegisterDeviceRequest(string DeviceToken, string Platform);

/// <summary>The device token is never returned.</summary>
public sealed record DeviceResponse(
    Guid Id, string Platform, bool IsActive, DateTime RegisteredAtUtc, DateTime LastUpdatedAtUtc, string? DeactivationReason);
