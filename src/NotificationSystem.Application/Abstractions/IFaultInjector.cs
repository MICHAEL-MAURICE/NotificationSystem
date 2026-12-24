namespace NotificationSystem.Application.Abstractions;

/// <summary>The points at which a crash has a distinct and interesting consequence.</summary>
public enum FaultPoint
{
    None,
    OutboxAfterClaim,
    OutboxAfterPublish,
    ConsumerAfterClaim,
    ConsumerAfterDelivery,
}

/// <summary>Lets failure simulations stop the process at an exact point. Does nothing unless explicitly enabled.</summary>
public interface IFaultInjector
{
    ValueTask HitAsync(FaultPoint point, CancellationToken cancellationToken);
}

public sealed class NoFaultInjector : IFaultInjector
{
    public ValueTask HitAsync(FaultPoint point, CancellationToken cancellationToken) => ValueTask.CompletedTask;
}
