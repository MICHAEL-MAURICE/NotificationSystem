namespace NotificationSystem.Domain.Ranking;

/// <summary>
/// The ranking and aging rules. This is the reference implementation of the formula: the SQL in the outbox claim
/// query must return the same scores, and an integration test compares the two.
/// </summary>
public sealed record RankingPolicy(
    bool Enabled, bool AgingEnabled, TimeSpan AgingInterval, int AgingIncrement, int MaximumRankingScore)
{
    public static readonly RankingPolicy Default = new(true, true, TimeSpan.FromMinutes(5), 2, RankingLimits.MaximumScore);

    /// <summary>
    /// <c>min(Maximum, Base + floor(waiting / interval) * increment)</c>. With ranking disabled every message scores
    /// zero, which leaves only the oldest-first tie-breaker.
    /// </summary>
    public int CalculateEffectiveScore(int baseScore, DateTime createdAtUtc, DateTime nowUtc)
    {
        if (!Enabled)
        {
            return 0;
        }

        return (int)Math.Min(MaximumRankingScore, baseScore + CalculateAgingBonus(createdAtUtc, nowUtc));
    }

    public long CalculateAgingBonus(DateTime createdAtUtc, DateTime nowUtc)
    {
        // A message "from the future" (clock skew between hosts) has waited zero time, never negative time.
        var waiting = nowUtc - createdAtUtc;
        if (!AgingEnabled || AgingInterval <= TimeSpan.Zero || waiting <= TimeSpan.Zero)
        {
            return 0;
        }

        return waiting.Ticks / AgingInterval.Ticks * AgingIncrement;
    }
}
