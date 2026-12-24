using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NotificationSystem.Application.Delivery;

namespace NotificationSystem.Infrastructure.Push;

public enum FakeFcmMode
{
    Normal,
    Outage,
    RateLimited,
}

/// <summary>Changes the fake provider's behaviour while it runs, which is how a Firebase outage is simulated.</summary>
public sealed class FakeFcmControl
{
    private int _calls;

    public FakeFcmMode Mode { get; set; }

    /// <summary>Every device send the provider was asked to perform, including repeated ones.</summary>
    public int Calls => Volatile.Read(ref _calls);

    /// <summary>What reached "Firebase", for assertions about repeated sends.</summary>
    public ConcurrentQueue<(Guid DeliveryId, Guid DeviceId)> Accepted { get; } = new();

    internal void CountCall() => Interlocked.Increment(ref _calls);
}

/// <summary>
/// A stand-in for Firebase. The token prefix selects the result: <c>fake-invalid</c>, <c>fake-permanent</c>,
/// <c>fake-transient</c> (always) and <c>fake-flaky</c> (fails on the first attempt only). Any other token is accepted.
/// </summary>
public sealed class FakePushProvider(FakeFcmControl control, IOptions<FcmOptions> options, TimeProvider clock, ILogger<FakePushProvider> logger)
    : IPushNotificationProvider
{
    private const int MaximumRemembered = 10_000;
    private readonly ConcurrentDictionary<(Guid, Guid), bool> _seen = new();

    public async Task<IReadOnlyList<PushResult>> SendAsync(
        PushContent content, IReadOnlyList<PushTarget> targets, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(options.Value.FakeLatencyMilliseconds), clock, cancellationToken);
        var results = targets.Select(target => Send(content, target)).ToList();
        logger.LogDebug("Fake FCM: {Accepted} of {Total} devices accepted delivery {DeliveryId}",
            results.Count(result => result.Outcome == PushOutcome.Accepted), results.Count, content.DeliveryId);
        return results;
    }

    private PushResult Send(PushContent content, PushTarget target)
    {
        control.CountCall();
        switch (control.Mode)
        {
            case FakeFcmMode.Outage:
                return new PushResult(target.DeviceId, PushOutcome.Transient, ErrorCode: "UNAVAILABLE", Error: "Simulated outage.");
            case FakeFcmMode.RateLimited:
                return new PushResult(
                    target.DeviceId, PushOutcome.RateLimited, ErrorCode: "QUOTA_EXCEEDED", Error: "Simulated quota.", RetryAfter: TimeSpan.FromSeconds(3));
        }

        if (target.Token.StartsWith("fake-invalid", StringComparison.Ordinal))
        {
            return new PushResult(target.DeviceId, PushOutcome.InvalidToken, ErrorCode: "UNREGISTERED", Error: "Simulated invalid token.");
        }

        if (target.Token.StartsWith("fake-permanent", StringComparison.Ordinal))
        {
            return new PushResult(target.DeviceId, PushOutcome.Permanent, ErrorCode: "THIRD_PARTY_AUTH_ERROR", Error: "Simulated permanent error.");
        }

        if (target.Token.StartsWith("fake-transient", StringComparison.Ordinal)
            || (target.Token.StartsWith("fake-flaky", StringComparison.Ordinal) && _seen.TryAdd((content.DeliveryId, target.DeviceId), true)))
        {
            return new PushResult(target.DeviceId, PushOutcome.Transient, ErrorCode: "INTERNAL", Error: "Simulated transient error.");
        }

        control.Accepted.Enqueue((content.DeliveryId, target.DeviceId));
        while (control.Accepted.Count > MaximumRemembered)
        {
            control.Accepted.TryDequeue(out _);
        }

        return new PushResult(target.DeviceId, PushOutcome.Accepted, $"fake/{Guid.NewGuid():N}");
    }
}
