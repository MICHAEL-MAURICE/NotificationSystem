using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using NotificationSystem.Application.Delivery;

namespace NotificationSystem.Infrastructure.Push;

/// <summary>Smooths bursts so that this process stays below its share of the provider quota.</summary>
public sealed class RateLimitedPushProvider : IPushNotificationProvider, IDisposable
{
    private readonly IPushNotificationProvider _inner;
    private readonly TokenBucketRateLimiter _limiter;
    private readonly int _limit;

    public RateLimitedPushProvider(IPushNotificationProvider inner, IOptions<FcmOptions> options)
    {
        _inner = inner;
        _limit = options.Value.MaximumMessagesPerSecond;
        _limiter = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = _limit,
            TokensPerPeriod = _limit,
            ReplenishmentPeriod = TimeSpan.FromSeconds(1),
            QueueLimit = _limit * 5,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        });
    }

    public async Task<IReadOnlyList<PushResult>> SendAsync(
        PushContent content, IReadOnlyList<PushTarget> targets, CancellationToken cancellationToken)
    {
        var results = new List<PushResult>(targets.Count);
        foreach (var chunk in targets.Chunk(_limit))
        {
            using var lease = await _limiter.AcquireAsync(chunk.Length, cancellationToken);
            results.AddRange(lease.IsAcquired
                ? await _inner.SendAsync(content, chunk, cancellationToken)
                : chunk.Select(target => new PushResult(
                    target.DeviceId, PushOutcome.RateLimited, ErrorCode: "LOCAL_RATE_LIMIT", RetryAfter: TimeSpan.FromSeconds(5))));
        }

        return results;
    }

    public void Dispose() => _limiter.Dispose();
}
