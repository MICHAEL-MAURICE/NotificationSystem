using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using NotificationSystem.Application.Outbox;
using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Messaging;
using NotificationSystem.Domain.Notifications;

namespace NotificationSystem.Infrastructure.Persistence;

/// <summary>The outbox as a ranked, leased work queue in SQL Server.</summary>
public sealed class OutboxStore(NotificationDbContext db, TimeProvider clock) : IOutboxStore
{
    /// <summary>
    /// Ranks and claims in one atomic statement, without reading the whole backlog.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Among messages with the same base score, an older one never has a lower effective score, because aging only
    /// grows with waiting time. The best N messages overall must therefore be among the oldest N of each
    /// (channel, base score) group. <c>Buckets</c> finds the groups that exist by skipping through the index, and
    /// <c>Candidates</c> reads at most N rows from each. The work depends on the number of distinct scores and the
    /// batch size, not on the size of the backlog.
    /// </para>
    /// <para>
    /// UPDLOCK reserves candidate rows until the UPDATE. READPAST makes a second worker skip reserved rows instead of
    /// waiting. The index hint keeps the plan fixed although the statistics of a queue table are always out of date.
    /// The status values are literals because a parameter would not match the filtered index.
    /// </para>
    /// </remarks>
    public const string ClaimSql = """
        WITH Buckets AS (
            SELECT channels.Channel, first.BaseRankingScore
            FROM (VALUES (CAST(1 AS tinyint)), (CAST(2 AS tinyint))) AS channels (Channel)
            CROSS APPLY (
                SELECT TOP (1) o.BaseRankingScore
                FROM dbo.OutboxMessages AS o WITH (INDEX (IX_OutboxMessages_Claim))
                WHERE o.Channel = channels.Channel AND o.Status IN (0, 3)
                ORDER BY o.BaseRankingScore) AS first
            WHERE (channels.Channel & @Channels) <> 0
            UNION ALL
            SELECT following.Channel, following.BaseRankingScore
            FROM (
                SELECT o.Channel, o.BaseRankingScore,
                       ROW_NUMBER() OVER (PARTITION BY o.Channel ORDER BY o.BaseRankingScore) AS Position
                FROM Buckets AS b
                INNER JOIN dbo.OutboxMessages AS o WITH (INDEX (IX_OutboxMessages_Claim))
                    ON o.Channel = b.Channel AND o.BaseRankingScore > b.BaseRankingScore
                WHERE o.Status IN (0, 3)) AS following
            WHERE following.Position = 1
        ),
        Candidates AS (
            SELECT TOP (@BatchSize) oldest.Id, ranked.EffectiveScore
            FROM Buckets AS b
            CROSS APPLY (
                SELECT TOP (@BatchSize) o.Id, o.CreatedAtUtc
                FROM dbo.OutboxMessages AS o WITH (UPDLOCK, READPAST, ROWLOCK, INDEX (IX_OutboxMessages_Claim))
                WHERE o.Channel = b.Channel AND o.BaseRankingScore = b.BaseRankingScore
                  AND o.Status IN (0, 3) AND o.AvailableAtUtc <= @Now
                ORDER BY o.CreatedAtUtc, o.Id) AS oldest
            CROSS APPLY (
                SELECT CASE WHEN oldest.CreatedAtUtc < @Now
                            THEN DATEDIFF_BIG(MICROSECOND, oldest.CreatedAtUtc, @Now) / @AgingIntervalMicroseconds * @AgingIncrement
                            ELSE 0 END AS AgingBonus) AS aging
            CROSS APPLY (
                SELECT CASE WHEN @RankingEnabled = 0 THEN 0
                            WHEN b.BaseRankingScore + aging.AgingBonus > @MaximumScore THEN @MaximumScore
                            ELSE b.BaseRankingScore + aging.AgingBonus END AS EffectiveScore) AS ranked
            ORDER BY ranked.EffectiveScore DESC, oldest.CreatedAtUtc, oldest.Id
        )
        UPDATE o
        SET o.Status = 1,
            o.LockOwner = @WorkerId,
            o.LockedUntilUtc = @LockedUntil,
            o.AttemptCount = o.AttemptCount + 1,
            o.LastAttemptAtUtc = @Now
        OUTPUT inserted.Id, inserted.NotificationDeliveryId, inserted.Channel, inserted.Payload, inserted.BaseRankingScore,
               CAST(c.EffectiveScore AS int) AS EffectiveScore, inserted.CorrelationId, inserted.TraceParent,
               inserted.CreatedAtUtc, inserted.AttemptCount
        FROM Candidates AS c
        INNER LOOP JOIN dbo.OutboxMessages AS o ON o.Id = c.Id
        OPTION (MAXRECURSION 210);
        """;

    public async Task<IReadOnlyList<ClaimedOutboxMessage>> ClaimBatchAsync(OutboxClaimRequest request, CancellationToken cancellationToken)
    {
        var rows = await db.Database.SqlQueryRaw<ClaimedRow>(ClaimSql, CreateClaimParameters(request)).ToListAsync(cancellationToken);

        // OUTPUT does not promise an order.
        return
        [
            .. rows.OrderByDescending(row => row.EffectiveScore).ThenBy(row => row.CreatedAtUtc).ThenBy(row => new System.Data.SqlTypes.SqlGuid(row.Id))
                .Select(row => new ClaimedOutboxMessage(
                    row.Id, row.NotificationDeliveryId, (NotificationChannel)row.Channel, row.Payload, row.BaseRankingScore,
                    row.EffectiveScore, row.CorrelationId, row.TraceParent, DateTime.SpecifyKind(row.CreatedAtUtc, DateTimeKind.Utc),
                    row.AttemptCount)),
        ];
    }

    public static object[] CreateClaimParameters(OutboxClaimRequest request)
    {
        var ranking = request.Ranking;
        var interval = Math.Max(1, ranking.AgingInterval.Ticks / TimeSpan.TicksPerMicrosecond);
        return
        [
            new SqlParameter("@Channels", (byte)request.Channels),
            new SqlParameter("@BatchSize", request.BatchSize),
            Utc("@Now", request.NowUtc),
            Utc("@LockedUntil", request.NowUtc + request.LeaseDuration),
            new SqlParameter("@WorkerId", request.WorkerId),
            new SqlParameter("@RankingEnabled", ranking.Enabled),
            new SqlParameter("@AgingIntervalMicroseconds", interval),
            new SqlParameter("@AgingIncrement", ranking.AgingEnabled ? ranking.AgingIncrement : 0),
            new SqlParameter("@MaximumScore", ranking.MaximumRankingScore),
        ];
    }

    public Task<int> RecoverExpiredLeasesAsync(DateTime nowUtc, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlRawAsync(
            """
            UPDATE o
            SET o.Status = 3, o.LockOwner = NULL, o.LockedUntilUtc = NULL, o.AvailableAtUtc = @Now,
                o.LastError = N'Recovered: the lease expired before a result was recorded.'
            FROM dbo.OutboxMessages AS o WITH (READPAST, ROWLOCK, INDEX (IX_OutboxMessages_Lease))
            WHERE o.Status = 1 AND o.LockedUntilUtc <= @Now;
            """,
            [Utc("@Now", nowUtc)], cancellationToken);

    public Task<int> MarkPublishedAsync(
        string workerId, IReadOnlyCollection<PublishedOutboxMessage> messages, DateTime nowUtc, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlRawAsync(
            """
            UPDATE o
            SET o.Status = 2, o.PublishedAtUtc = @Now, o.PublishedRankingScore = m.RankingScore, o.PublishedPriority = m.Priority,
                o.LockOwner = NULL, o.LockedUntilUtc = NULL, o.LastError = NULL
            FROM OPENJSON(@Messages) WITH (Id uniqueidentifier, RankingScore int, Priority tinyint) AS m
            INNER LOOP JOIN dbo.OutboxMessages AS o ON o.Id = m.Id
            WHERE o.Status = 1 AND o.LockOwner = @WorkerId;
            """,
            [Json("@Messages", messages), Utc("@Now", nowUtc), new SqlParameter("@WorkerId", workerId)], cancellationToken);

    public Task<int> ScheduleRetriesAsync(string workerId, IReadOnlyCollection<OutboxRetry> retries, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlRawAsync(
            """
            UPDATE o
            SET o.Status = 3, o.AvailableAtUtc = r.AvailableAtUtc, o.LastError = LEFT(r.Error, 1000),
                o.AttemptCount = o.AttemptCount - CASE WHEN r.CountsAsAttempt = 1 THEN 0 ELSE 1 END,
                o.LockOwner = NULL, o.LockedUntilUtc = NULL
            FROM OPENJSON(@Retries)
                 WITH (Id uniqueidentifier, AvailableAtUtc datetime2(7), Error nvarchar(max), CountsAsAttempt bit) AS r
            INNER LOOP JOIN dbo.OutboxMessages AS o ON o.Id = r.Id
            WHERE o.Status = 1 AND o.LockOwner = @WorkerId;
            """,
            [Json("@Retries", retries), new SqlParameter("@WorkerId", workerId)], cancellationToken);

    public async Task MarkFailedAsync(
        string workerId, ClaimedOutboxMessage message, string errorCode, string error, DateTime nowUtc, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var delivery = await db.NotificationDeliveries.SingleAsync(row => row.Id == message.NotificationDeliveryId, cancellationToken);
        if (!delivery.Status.IsTerminal())
        {
            delivery.Fail(errorCode, error, nowUtc);
        }

        db.FailedMessages.Add(new FailedMessage(
            SequentialGuid.Create(clock), message.Id, message.NotificationDeliveryId, FailureSource.Publisher,
            FailureCategory.RetriesExhausted, message.Channel, message.Payload, errorCode, error, message.AttemptCount, nowUtc));

        var storedError = Truncation.Error(error);
        await db.SaveAtomicallyAsync(
            async ct =>
            {
                var updated = await db.OutboxMessages
                    .Where(row => row.Id == message.Id && row.Status == OutboxStatus.Processing && row.LockOwner == workerId)
                    .ExecuteUpdateAsync(
                        set => set.SetProperty(row => row.Status, OutboxStatus.Failed)
                            .SetProperty(row => row.LastError, storedError)
                            .SetProperty(row => row.LockOwner, (string?)null)
                            .SetProperty(row => row.LockedUntilUtc, (DateTime?)null),
                        ct);
                if (updated == 0)
                {
                    throw new InvalidOperationException($"Outbox message {message.Id} is no longer leased to {workerId}.");
                }
            },
            cancellationToken);
        db.ChangeTracker.Clear();
    }

    public async Task<OutboxState> GetStateAsync(CancellationToken cancellationToken)
    {
        // Two literal statuses, so the small filtered index answers both questions.
        var state = await db.Database.SqlQueryRaw<StateRow>(
            """
            SELECT COUNT_BIG(*) AS Backlog, MIN(o.CreatedAtUtc) AS Oldest
            FROM dbo.OutboxMessages AS o WITH (INDEX (IX_OutboxMessages_Claim))
            WHERE o.Status IN (0, 3)
            """).SingleAsync(cancellationToken);
        return new OutboxState(state.Backlog, state.Oldest is { } oldest ? DateTime.SpecifyKind(oldest, DateTimeKind.Utc) : null);
    }

    private static SqlParameter Utc(string name, DateTime value) => new(name, System.Data.SqlDbType.DateTime2) { Value = value };

    private static SqlParameter Json<T>(string name, IReadOnlyCollection<T> rows) =>
        new(name, System.Data.SqlDbType.NVarChar, -1) { Value = JsonSerializer.Serialize(rows) };

    private sealed record ClaimedRow(
        Guid Id, Guid NotificationDeliveryId, byte Channel, string Payload, int BaseRankingScore, int EffectiveScore,
        string CorrelationId, string? TraceParent, DateTime CreatedAtUtc, int AttemptCount);

    private sealed record StateRow(long Backlog, DateTime? Oldest);
}
