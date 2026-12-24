using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Notifications;

namespace NotificationSystem.Application.Delivery;

/// <summary>Everything a channel needs to deliver one notification to one user.</summary>
public sealed record DeliveryContext(
    Guid DeliveryId, Guid NotificationId, string UserId, string NotificationType, string Title, string Body,
    DateTime CreatedAtUtc, int AttemptNumber);

public enum ChannelOutcome
{
    Succeeded,
    TransientFailure,
    PermanentFailure,
}

public sealed record ChannelDeliveryResult(
    ChannelOutcome Outcome, DeliveryStatus SuccessStatus, string? ErrorCode, string? Error, TimeSpan? RetryAfter, bool PartiallyAccepted)
{
    public static ChannelDeliveryResult Success(DeliveryStatus status, string? note = null) =>
        new(ChannelOutcome.Succeeded, status, null, note, null, false);

    /// <param name="retryAfter">The provider's own waiting time, if it gave one.</param>
    /// <param name="partiallyAccepted">Some destinations already accepted the message.</param>
    public static ChannelDeliveryResult Transient(
        string errorCode, string? error, TimeSpan? retryAfter = null, bool partiallyAccepted = false) =>
        new(ChannelOutcome.TransientFailure, default, errorCode, error, retryAfter, partiallyAccepted);

    public static ChannelDeliveryResult Permanent(string errorCode, string? error) =>
        new(ChannelOutcome.PermanentFailure, default, errorCode, error, null, false);
}

/// <summary>
/// The channel-specific part of a delivery. A handler may add entities (attempts, device results) to the current
/// database context; the processor saves them together with the outcome.
/// </summary>
public interface IChannelDeliveryHandler
{
    NotificationChannel Channel { get; }

    Task<ChannelDeliveryResult> DeliverAsync(DeliveryContext context, CancellationToken cancellationToken);
}
