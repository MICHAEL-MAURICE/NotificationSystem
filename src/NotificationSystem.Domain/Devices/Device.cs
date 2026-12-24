using System.Security.Cryptography;
using System.Text;

namespace NotificationSystem.Domain.Devices;

public enum DevicePlatform : byte
{
    Android = 1,
    iOS = 2,
    Web = 3,
}

/// <summary>An app installation that can receive push notifications. The token is sensitive and must not be logged.</summary>
public sealed class Device
{
    private Device() { }

    public Guid Id { get; private set; }
    public string UserId { get; private set; } = null!;
    public string DeviceToken { get; private set; } = null!;

    /// <summary>SHA-256 of the token. FCM tokens can exceed SQL Server's index key limit, so uniqueness uses the hash.</summary>
    public string TokenHash { get; private set; } = null!;

    public DevicePlatform Platform { get; private set; }
    public bool IsActive { get; private set; }
    public DateTime RegisteredAtUtc { get; private set; }
    public DateTime LastUpdatedAtUtc { get; private set; }
    public DateTime? DeactivatedAtUtc { get; private set; }
    public string? DeactivationReason { get; private set; }

    public static Device Register(Guid id, string userId, string token, DevicePlatform platform, DateTime nowUtc)
    {
        var device = new Device { Id = id, DeviceToken = token, TokenHash = Hash(token), RegisteredAtUtc = nowUtc };
        device.Reassign(userId, platform, nowUtc);
        return device;
    }

    /// <summary>
    /// A token identifies an installation, not a person. When someone else signs in on the same phone the token moves
    /// to them, so the previous user's notifications stop appearing there.
    /// </summary>
    public void Reassign(string userId, DevicePlatform platform, DateTime nowUtc)
    {
        UserId = userId;
        Platform = platform;
        IsActive = true;
        LastUpdatedAtUtc = nowUtc;
        DeactivatedAtUtc = null;
        DeactivationReason = null;
    }

    public void Deactivate(string reason, DateTime nowUtc)
    {
        IsActive = false;
        LastUpdatedAtUtc = nowUtc;
        DeactivatedAtUtc = nowUtc;
        DeactivationReason = reason;
    }

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
