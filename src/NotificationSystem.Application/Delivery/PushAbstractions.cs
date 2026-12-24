namespace NotificationSystem.Application.Delivery;

public sealed record PushContent(Guid NotificationId, Guid DeliveryId, string Type, string Title, string Body);

/// <summary>A destination. <see cref="ToString"/> is overridden so that the token cannot reach a log by accident.</summary>
public sealed record PushTarget(Guid DeviceId, string Token)
{
    public override string ToString() => $"device {DeviceId}";
}

public enum PushOutcome
{
    /// <summary>The provider accepted the message. It has not confirmed that the device received it.</summary>
    Accepted,
    Transient,
    RateLimited,

    /// <summary>The token will never work again.</summary>
    InvalidToken,
    Permanent,
}

public sealed record PushResult(
    Guid DeviceId, PushOutcome Outcome, string? ProviderMessageId = null, string? ErrorCode = null, string? Error = null,
    TimeSpan? RetryAfter = null);

public interface IPushNotificationProvider
{
    /// <summary>Returns exactly one result per target. Provider errors are reported as results, not exceptions.</summary>
    Task<IReadOnlyList<PushResult>> SendAsync(PushContent content, IReadOnlyList<PushTarget> targets, CancellationToken cancellationToken);
}
