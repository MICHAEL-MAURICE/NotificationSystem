using Microsoft.Extensions.Time.Testing;
using NotificationSystem.Application.Ranking;
using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Ranking;

namespace NotificationSystem.UnitTests;

public sealed class RankingTests
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(TestData.Now));

    [Theory] // the example from the requirements: LikeReceived, base score 20
    [InlineData(0, 20)]
    [InlineData(4, 20)]
    [InlineData(5, 22)]
    [InlineData(10, 24)]
    [InlineData(30, 32)]
    [InlineData(60, 44)]
    public void Aging_adds_the_increment_for_each_full_interval(int minutes, int expected)
    {
        _clock.Advance(TimeSpan.FromMinutes(minutes));

        Assert.Equal(expected, RankingPolicy.Default.CalculateEffectiveScore(20, TestData.Now, _clock.GetUtcNow().UtcDateTime));
    }

    [Fact]
    public void An_interval_counts_only_when_it_is_complete()
    {
        var interval = RankingPolicy.Default.AgingInterval;

        Assert.Equal(20, Score(20, interval - TimeSpan.FromTicks(1)));
        Assert.Equal(22, Score(20, interval));
    }

    [Theory]
    [InlineData(20, 100 * 60)]
    [InlineData(99, 5)]
    [InlineData(100, 0)]
    public void The_effective_score_never_exceeds_the_maximum(int baseScore, int minutes) =>
        Assert.Equal(100, Score(baseScore, TimeSpan.FromMinutes(minutes)));

    [Fact]
    public void A_configured_maximum_also_limits_the_base_score() =>
        Assert.Equal(70, (RankingPolicy.Default with { MaximumRankingScore = 70 }).CalculateEffectiveScore(90, TestData.Now, TestData.Now));

    [Fact]
    public void A_very_long_wait_does_not_overflow() => Assert.Equal(100, Score(0, TimeSpan.FromDays(3650)));

    [Fact]
    public void Clock_skew_does_not_reduce_the_score() => Assert.Equal(50, Score(50, TimeSpan.FromMinutes(-30)));

    [Fact]
    public void Aging_can_be_switched_off() =>
        Assert.Equal(20, (RankingPolicy.Default with { AgingEnabled = false }).CalculateEffectiveScore(20, TestData.Now, TestData.Now.AddDays(1)));

    [Fact]
    public void Without_ranking_every_message_is_equal() =>
        Assert.Equal(0, (RankingPolicy.Default with { Enabled = false }).CalculateEffectiveScore(100, TestData.Now, TestData.Now.AddDays(1)));

    [Fact] // the property that lets the claim query read only the oldest rows of each score
    public void With_equal_base_scores_an_older_message_never_ranks_lower()
    {
        var random = new Random(42);
        for (var i = 0; i < 1000; i++)
        {
            var baseScore = random.Next(0, 101);
            var younger = TimeSpan.FromSeconds(random.Next(0, 100_000));
            var older = younger + TimeSpan.FromSeconds(random.Next(0, 100_000));
            Assert.True(Score(baseScore, older) >= Score(baseScore, younger));
        }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(30, 0)]
    [InlineData(31, 1)]
    [InlineData(60, 1)]
    [InlineData(61, 2)]
    [InlineData(80, 2)]
    [InlineData(81, 3)]
    [InlineData(100, 3)]
    public void Scores_map_to_broker_priorities(int score, byte priority) => Assert.Equal(priority, BrokerPriorityMap.Default.Map(score));

    [Fact]
    public void The_priority_mapping_is_configurable()
    {
        var options = new NotificationRankingOptions
        {
            PriorityBands = [new() { MinimumScore = 0, Priority = 1 }, new() { MinimumScore = 50, Priority = 5 }],
        };

        var map = options.ToPriorityMap(maximumPriority: 5);

        Assert.Equal(1, map.Map(49));
        Assert.Equal(5, map.Map(50));
    }

    [Fact]
    public void Invalid_priority_mappings_are_rejected()
    {
        Assert.Throws<DomainException>(() => new BrokerPriorityMap([], 3));
        Assert.Throws<DomainException>(() => new BrokerPriorityMap([new(10, 0)], 3)); // scores 0-9 are not covered
        Assert.Throws<DomainException>(() => new BrokerPriorityMap([new(0, 0), new(50, 4)], 3)); // above the queue's maximum
        Assert.Throws<DomainException>(() => new BrokerPriorityMap([new(0, 2), new(50, 1)], 3)); // inverted
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void A_base_score_outside_the_range_is_rejected(int score) =>
        Assert.Throws<DomainException>(() => TestData.Type().SetBaseRankingScore(score, TestData.Now));

    [Fact]
    public void Changing_the_configured_score_does_not_affect_existing_notifications()
    {
        var type = TestData.Type(score: 50);
        var existing = TestData.Notification(type);

        type.SetBaseRankingScore(90, TestData.Now);

        Assert.Equal(50, existing.BaseRankingScore);
        Assert.Equal(90, TestData.Notification(type).BaseRankingScore);
    }

    private static int Score(int baseScore, TimeSpan waited) =>
        RankingPolicy.Default.CalculateEffectiveScore(baseScore, TestData.Now, TestData.Now + waited);
}
