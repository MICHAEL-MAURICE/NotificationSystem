using System.ComponentModel.DataAnnotations;
using NotificationSystem.Domain.Ranking;

namespace NotificationSystem.Application.Ranking;

public sealed class NotificationRankingOptions : IValidatableObject
{
    public const string SectionName = "NotificationRanking";

    /// <summary>When false every message scores 0 and the outbox is first-in, first-out.</summary>
    public bool Enabled { get; set; } = true;
    public bool AgingEnabled { get; set; } = true;

    /// <summary>May be fractional, which is useful for demonstrations.</summary>
    [Range(0.001, 100_000)] public double AgingIntervalMinutes { get; set; } = 5;
    [Range(0, RankingLimits.MaximumScore)] public int AgingIncrement { get; set; } = 2;
    [Range(1, RankingLimits.MaximumScore)] public int MaximumRankingScore { get; set; } = RankingLimits.MaximumScore;

    /// <summary>Score bands for the RabbitMQ priority. Empty means the defaults: 81, 61, 31 and 0.</summary>
    public List<PriorityBandOptions> PriorityBands { get; set; } = [];

    public RankingPolicy ToPolicy() =>
        new(Enabled, AgingEnabled, TimeSpan.FromMinutes(AgingIntervalMinutes), AgingIncrement, MaximumRankingScore);

    public BrokerPriorityMap ToPriorityMap(byte maximumPriority) => PriorityBands.Count == 0
        ? BrokerPriorityMap.Default
        : new BrokerPriorityMap(PriorityBands.Select(band => new BrokerPriorityBand(band.MinimumScore, band.Priority)), maximumPriority);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        string? error = null;
        try
        {
            ToPriorityMap(byte.MaxValue);
        }
        catch (Domain.Common.DomainException exception)
        {
            error = exception.Message;
        }

        if (error is not null)
        {
            yield return new ValidationResult(error, [nameof(PriorityBands)]);
        }
    }
}

public sealed class PriorityBandOptions
{
    public int MinimumScore { get; set; }
    public byte Priority { get; set; }
}
