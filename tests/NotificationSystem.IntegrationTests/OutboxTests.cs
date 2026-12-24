using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using NotificationSystem.Application.Outbox;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Messaging;
using NotificationSystem.Domain.Notifications;
using NotificationSystem.Domain.Ranking;
using NotificationSystem.Infrastructure.Persistence;

namespace NotificationSystem.IntegrationTests;

/// <summary>Ranking, aging and leasing against a real SQL Server. Time is a parameter, so nothing has to wait.</summary>
public sealed class OutboxTests(Containers containers) : SystemTest(containers)
{
    private const NotificationChannel Both = NotificationChannel.SignalR | NotificationChannel.FCM;
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    [Fact]
    public async Task Higher_effective_scores_are_claimed_first()
    {
        await SeedAsync((20, 0), (100, 0), (50, 0), (80, 0));

        var claimed = await ClaimAsync(batchSize: 3);

        Assert.Equal([100, 80, 50], claimed.Select(message => message.EffectiveScore));
    }

    [Fact]
    public async Task Aging_lifts_a_waiting_message_above_a_newer_one_without_touching_its_row()
    {
        // 20 + 2 * floor(140 / 5) = 76, which passes the newer message's 60.
        var ids = await SeedAsync((20, 140), (60, 0));
        await using var db = System.CreateDbContext();
        var before = await db.OutboxMessages.AsNoTracking().SingleAsync(row => row.Id == ids[0], Cancel);

        var claimed = await ClaimAsync(batchSize: 2);

        Assert.Equal([(ids[0], 76), (ids[1], 60)], claimed.Select(message => (message.Id, message.EffectiveScore)));
        Assert.Equal(20, before.BaseRankingScore);
        Assert.Equal(20, claimed[0].BaseRankingScore); // the stored score never changed
    }

    [Fact]
    public async Task Equal_scores_are_claimed_oldest_first()
    {
        var ids = await SeedAsync((50, 1), (50, 3), (50, 2));

        var claimed = await ClaimAsync(batchSize: 3);

        Assert.Equal([ids[1], ids[2], ids[0]], claimed.Select(message => message.Id));
    }

    [Fact]
    public async Task Messages_capped_at_the_maximum_are_claimed_oldest_first_whatever_their_base_score()
    {
        var ids = await SeedAsync((100, 1), (20, 60 * 24));

        var claimed = await ClaimAsync(batchSize: 2);

        Assert.Equal([ids[1], ids[0]], claimed.Select(message => message.Id));
        Assert.All(claimed, message => Assert.Equal(100, message.EffectiveScore));
    }

    [Theory]
    [InlineData(true, true, 5, 2, 100)]
    [InlineData(true, true, 0.75, 3, 90)]
    [InlineData(true, false, 5, 2, 100)]
    [InlineData(false, true, 5, 2, 100)]
    public async Task The_SQL_query_and_the_domain_rule_agree(bool enabled, bool aging, double intervalMinutes, int increment, int maximum)
    {
        var policy = new RankingPolicy(enabled, aging, TimeSpan.FromMinutes(intervalMinutes), increment, maximum);
        var random = new Random(7);
        await SeedAsync([.. Enumerable.Range(0, 200).Select(_ => (random.Next(0, 101), random.NextDouble() * 400 - 5))]);
        await using var db = System.CreateDbContext();
        var expected = (await db.OutboxMessages.AsNoTracking().ToListAsync(Cancel))
            .Select(row => (row.Id, Score: policy.CalculateEffectiveScore(row.BaseRankingScore, row.CreatedAtUtc, Now), row.CreatedAtUtc))
            .OrderByDescending(row => row.Score).ThenBy(row => row.CreatedAtUtc).Select(row => (row.Id, row.Score)).ToList();

        var actual = new List<(Guid, int)>();
        while (await ClaimAsync(batchSize: 30, policy: policy) is { Count: > 0 } batch)
        {
            actual.AddRange(batch.Select(message => (message.Id, message.EffectiveScore)));
        }

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task Concurrent_workers_never_claim_the_same_message()
    {
        await SeedAsync([.. Enumerable.Range(0, 2000).Select(i => (i % 6 * 20, (double)(i % 300)))]);

        var claims = await Task.WhenAll(Enumerable.Range(0, 8).Select(async worker =>
        {
            var mine = new List<Guid>();
            for (var empty = 0; empty < 3;)
            {
                var batch = await ClaimAsync(batchSize: 25, workerId: $"worker-{worker}");
                empty = batch.Count == 0 ? empty + 1 : 0;
                mine.AddRange(batch.Select(message => message.Id));
            }

            return mine;
        }));

        var all = claims.SelectMany(ids => ids).ToList();
        Assert.Equal(2000, all.Count);
        Assert.Equal(2000, all.Distinct().Count());
        Assert.True(claims.Count(ids => ids.Count > 0) > 1, "Only one worker did all of the work.");
    }

    [Fact]
    public async Task Scenario_B_a_message_claimed_by_a_crashed_worker_is_recovered_when_its_lease_expires()
    {
        var id = (await SeedAsync((50, 0))).Single();
        Assert.Single(await ClaimAsync(workerId: "crashed"));

        _clock.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(0, await RecoverAsync());
        Assert.Empty(await ClaimAsync(workerId: "other"));

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, await RecoverAsync());
        var recovered = Assert.Single(await ClaimAsync(workerId: "other"));

        Assert.Equal(id, recovered.Id);
        Assert.Equal(2, recovered.AttemptCount);
    }

    [Fact]
    public async Task A_worker_that_lost_its_lease_cannot_change_the_message()
    {
        var id = (await SeedAsync((50, 0))).Single();
        await ClaimAsync(workerId: "slow");
        _clock.Advance(TimeSpan.FromMinutes(1));
        await RecoverAsync();
        await ClaimAsync(workerId: "current");

        await using var db = System.CreateDbContext();
        var store = new OutboxStore(db, _clock);
        Assert.Equal(0, await store.MarkPublishedAsync("slow", [new(id, 50, 1)], Now, Cancel));
        Assert.Equal(1, await store.MarkPublishedAsync("current", [new(id, 50, 1)], Now, Cancel));
    }

    [Fact]
    public async Task A_scheduled_retry_waits_for_its_time_and_an_outage_does_not_use_up_attempts()
    {
        var ids = await SeedAsync((50, 0), (40, 0));
        await ClaimAsync(batchSize: 2);
        await using var db = System.CreateDbContext();
        await new OutboxStore(db, _clock).ScheduleRetriesAsync(
            "worker", [new(ids[0], Now.AddSeconds(10), "nack", true), new(ids[1], Now.AddSeconds(10), "broker down", false)], Cancel);

        Assert.Empty(await ClaimAsync());
        _clock.Advance(TimeSpan.FromSeconds(10));
        var claimed = await ClaimAsync();

        Assert.Equal([2, 1], claimed.Select(message => message.AttemptCount));
    }

    [Fact]
    public async Task A_blocked_channel_does_not_hold_back_the_other()
    {
        await SeedAsync((100, 0));
        await SeedAsync(NotificationChannel.FCM, (20, 0));

        var claimed = await ClaimAsync(channels: NotificationChannel.FCM);

        Assert.Equal(NotificationChannel.FCM, Assert.Single(claimed).Channel);
    }

    private Task<List<Guid>> SeedAsync(params (int BaseScore, double AgeMinutes)[] rows) => SeedAsync(NotificationChannel.SignalR, rows);

    private async Task<List<Guid>> SeedAsync(NotificationChannel channel, params (int BaseScore, double AgeMinutes)[] rows)
    {
        await using var db = System.CreateDbContext();
        var type = await db.NotificationTypes.FirstAsync(Cancel);
        var template = await db.NotificationTemplates.FirstAsync(row => row.NotificationTypeId == type.Id && row.Channel == channel, Cancel);
        var notification = NotificationMessage.Create(Guid.NewGuid(), type, "en", "correlation", "tests", null, null, Now);
        notification.AddContent(template, "Title", "Body");
        var delivery = notification.AddRecipient("user", Guid.NewGuid).Deliveries.Single();
        var messages = rows.Select(row => OutboxMessage.Create(
            Guid.NewGuid(), notification.Id, delivery.Id, "test", channel, "{}", row.BaseScore, "correlation", null,
            Now.AddTicks(-(long)(row.AgeMinutes * TimeSpan.TicksPerMinute)))).ToList();
        db.Add(notification);
        db.AddRange(messages);
        await db.SaveChangesAsync(Cancel);

        // AvailableAtUtc must not exclude the messages that are "from the future".
        await db.OutboxMessages.ExecuteUpdateAsync(set => set.SetProperty(row => row.AvailableAtUtc, Now), Cancel);
        return [.. messages.Select(message => message.Id)];
    }

    private async Task<IReadOnlyList<ClaimedOutboxMessage>> ClaimAsync(
        int batchSize = 100, string workerId = "worker", RankingPolicy? policy = null, NotificationChannel channels = Both)
    {
        await using var db = System.CreateDbContext();
        return await new OutboxStore(db, _clock).ClaimBatchAsync(
            new OutboxClaimRequest(workerId, batchSize, channels, policy ?? RankingPolicy.Default, Now, TimeSpan.FromSeconds(30)), Cancel);
    }

    private async Task<int> RecoverAsync()
    {
        await using var db = System.CreateDbContext();
        return await new OutboxStore(db, _clock).RecoverExpiredLeasesAsync(Now, Cancel);
    }
}
