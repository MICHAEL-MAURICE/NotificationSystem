namespace NotificationSystem.Domain.Reliability;

/// <summary>Exponential backoff with "equal jitter": half of the delay is fixed and half is random.</summary>
/// <remarks>
/// Jitter stops messages that failed together from retrying together. Keeping half of the delay fixed guarantees a
/// minimum pause, which full jitter does not.
/// </remarks>
public sealed record BackoffPolicy(TimeSpan BaseDelay, TimeSpan MaximumDelay, int MaximumAttempts)
{
    /// <param name="attemptNumber">The number of the attempt that just failed, starting at 1.</param>
    /// <param name="random">A value in [0, 1).</param>
    public TimeSpan GetDelay(int attemptNumber, double random)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(attemptNumber, 1);

        // Capping the exponent avoids overflow for very large attempt numbers.
        var exponential = BaseDelay.TotalMilliseconds * Math.Pow(2, Math.Min(attemptNumber - 1, 30));
        var capped = Math.Min(exponential, MaximumDelay.TotalMilliseconds);
        return TimeSpan.FromMilliseconds((capped / 2) + (capped / 2 * random));
    }

    public TimeSpan GetDelay(int attemptNumber) => GetDelay(attemptNumber, Random.Shared.NextDouble());

    public bool IsExhausted(int attemptNumber) => attemptNumber >= MaximumAttempts;
}
