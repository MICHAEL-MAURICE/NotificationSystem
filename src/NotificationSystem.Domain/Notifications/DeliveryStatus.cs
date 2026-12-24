namespace NotificationSystem.Domain.Notifications;

/// <summary>What is known about one delivery. None of these values means "the user saw it".</summary>
public enum DeliveryStatus : byte
{
    /// <summary>Stored, not yet picked up by a consumer.</summary>
    Pending = 0,

    /// <summary>A consumer owns the delivery right now.</summary>
    Processing = 1,

    /// <summary>Handed to the SignalR infrastructure. The user may have been offline.</summary>
    Dispatched = 2,

    /// <summary>Firebase accepted the message for at least one device. This is not proof that a device received it.</summary>
    ProviderAccepted = 3,

    /// <summary>A transient failure occurred and another attempt is planned.</summary>
    RetryScheduled = 4,

    /// <summary>Terminal: a permanent error, or retries were exhausted. Can be replayed by an administrator.</summary>
    Failed = 5,

    /// <summary>Terminal: there was nothing to do, for example no registered device.</summary>
    Skipped = 6,
}

public static class DeliveryStatusRules
{
    private static readonly Dictionary<DeliveryStatus, DeliveryStatus[]> Allowed = new()
    {
        [DeliveryStatus.Pending] = [DeliveryStatus.Processing, DeliveryStatus.Failed],
        [DeliveryStatus.Processing] =
        [
            DeliveryStatus.Processing, // taken over after an abandoned lease
            DeliveryStatus.Dispatched, DeliveryStatus.ProviderAccepted,
            DeliveryStatus.RetryScheduled, DeliveryStatus.Failed, DeliveryStatus.Skipped,
        ],
        [DeliveryStatus.RetryScheduled] = [DeliveryStatus.Processing, DeliveryStatus.Failed],
        [DeliveryStatus.Failed] = [DeliveryStatus.Pending], // replay
        [DeliveryStatus.Dispatched] = [],
        [DeliveryStatus.ProviderAccepted] = [],
        [DeliveryStatus.Skipped] = [],
    };

    public static bool CanTransitionTo(this DeliveryStatus from, DeliveryStatus to) => Allowed[from].Contains(to);

    public static bool IsSuccessful(this DeliveryStatus status) =>
        status is DeliveryStatus.Dispatched or DeliveryStatus.ProviderAccepted or DeliveryStatus.Skipped;

    public static bool IsTerminal(this DeliveryStatus status) => status.IsSuccessful() || status is DeliveryStatus.Failed;
}
