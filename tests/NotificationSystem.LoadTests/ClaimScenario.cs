using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using NotificationSystem.Application.Outbox;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Ranking;
using NotificationSystem.Infrastructure.Persistence;

namespace NotificationSystem.LoadTests;

/// <summary>Shows that the claim query does not slow down with the backlog, while the straightforward query does.</summary>
public static class ClaimScenario
{
    /// <summary>The same result, written the obvious way: score every waiting row, sort, take the first.</summary>
    private const string NaiveSql = """
        SELECT TOP (@BatchSize) o.Id
        FROM dbo.OutboxMessages AS o
        WHERE o.Status IN (0, 3) AND o.AvailableAtUtc <= @Now
        ORDER BY IIF(o.BaseRankingScore + DATEDIFF_BIG(MICROSECOND, o.CreatedAtUtc, @Now) / @AgingIntervalMicroseconds * @AgingIncrement > @MaximumScore,
                     @MaximumScore, o.BaseRankingScore + DATEDIFF_BIG(MICROSECOND, o.CreatedAtUtc, @Now) / @AgingIntervalMicroseconds * @AgingIncrement) DESC,
                 o.CreatedAtUtc, o.Id
        """;

    public static async Task RunAsync(Arguments arguments, Report report)
    {
        var batch = arguments.Number("batch", 100);
        await using var lab = await OutboxLab.CreateAsync(arguments.Sql);
        var rows = new List<object[]>();
        foreach (var size in arguments.Numbers("sizes", 10_000, 100_000, 500_000))
        {
            await lab.SeedAsync(size);
            var naive = await MeasureAsync(20, async () =>
            {
                await using var db = lab.OpenContext();
                await db.Database.SqlQueryRaw<Guid>(NaiveSql, OutboxStore.CreateClaimParameters(Request(batch))).ToListAsync();
            });

            // Includes the UPDATE that takes the lease, which the naive measurement leaves out.
            var claim = await MeasureAsync(50, async () =>
            {
                await using var db = lab.OpenContext();
                var claimed = await new OutboxStore(db, TimeProvider.System).ClaimBatchAsync(Request(batch), CancellationToken.None);
                if (claimed.Count != batch)
                {
                    throw new InvalidOperationException($"Expected {batch} messages but claimed {claimed.Count}.");
                }
            });
            rows.Add([size, claim.Percentile(50), claim.Percentile(95), naive.Percentile(50), naive.Percentile(95)]);
        }

        report.Table(["Waiting messages", "Claim p50 ms", "Claim p95 ms", "Naive select p50 ms", "Naive select p95 ms"], rows);
    }

    private static OutboxClaimRequest Request(int batch) =>
        new("load-test", batch, NotificationChannel.SignalR | NotificationChannel.FCM, RankingPolicy.Default, DateTime.UtcNow, TimeSpan.FromMinutes(10));

    private static async Task<List<double>> MeasureAsync(int repetitions, Func<Task> action)
    {
        for (var i = 0; i < 5; i++)
        {
            await action(); // warm-up
        }

        var results = new List<double>();
        for (var i = 0; i < repetitions; i++)
        {
            var started = Stopwatch.GetTimestamp();
            await action();
            results.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        return results;
    }
}
