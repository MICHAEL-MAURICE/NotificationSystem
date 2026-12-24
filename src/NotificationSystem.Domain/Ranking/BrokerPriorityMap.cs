using NotificationSystem.Domain.Common;

namespace NotificationSystem.Domain.Ranking;

/// <summary>Scores of at least <paramref name="MinimumScore"/> are published with <paramref name="Priority"/>.</summary>
public sealed record BrokerPriorityBand(int MinimumScore, byte Priority);

/// <summary>Maps an effective ranking score (0-100) to one of a few RabbitMQ priority levels.</summary>
public sealed class BrokerPriorityMap
{
    private readonly BrokerPriorityBand[] _descendingBands;

    public BrokerPriorityMap(IEnumerable<BrokerPriorityBand> bands, byte maximumPriority)
    {
        _descendingBands = [.. bands.OrderByDescending(band => band.MinimumScore)];

        if (_descendingBands.Length == 0 || _descendingBands[^1].MinimumScore > RankingLimits.MinimumScore)
        {
            throw new DomainException("The priority bands must cover every score, starting at 0.");
        }

        if (_descendingBands.Any(band => band.Priority > maximumPriority))
        {
            throw new DomainException($"A priority band exceeds the queue's maximum priority of {maximumPriority}.");
        }

        if (_descendingBands.Zip(_descendingBands.Skip(1)).Any(pair =>
                pair.First.MinimumScore == pair.Second.MinimumScore || pair.First.Priority < pair.Second.Priority))
        {
            throw new DomainException("Priority bands need distinct scores, and a higher score must not map to a lower priority.");
        }
    }

    public static BrokerPriorityMap Default { get; } = new([new(81, 3), new(61, 2), new(31, 1), new(0, 0)], maximumPriority: 3);

    public byte Map(int effectiveScore)
    {
        foreach (var band in _descendingBands)
        {
            if (effectiveScore >= band.MinimumScore)
            {
                return band.Priority;
            }
        }

        return _descendingBands[^1].Priority;
    }
}
