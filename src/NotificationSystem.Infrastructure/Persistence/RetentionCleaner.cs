using System.ComponentModel.DataAnnotations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace NotificationSystem.Infrastructure.Persistence;

public sealed class RetentionOptions : IValidatableObject
{
    public const string SectionName = "Retention";

    public bool Enabled { get; set; } = true;
    [Range(1, 1440)] public int IntervalMinutes { get; set; } = 15;
    [Range(1, 10_000)] public int BatchSize { get; set; } = 1000;
    [Range(1, 3650)] public int PublishedOutboxDays { get; set; } = 7;

    /// <summary>
    /// Must be longer than any duplicate can take to arrive. Removing an idempotency record too early would let a late
    /// duplicate be delivered again.
    /// </summary>
    [Range(1, 3650)] public int ProcessedMessageDays { get; set; } = 30;
    [Range(1, 3650)] public int DeliveryAttemptDays { get; set; } = 30;
    [Range(1, 3650)] public int FailedMessageDays { get; set; } = 90;
    [Range(1, 3650)] public int NotificationDays { get; set; } = 90;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ProcessedMessageDays <= PublishedOutboxDays)
        {
            yield return new ValidationResult(
                "ProcessedMessageDays must exceed PublishedOutboxDays.", [nameof(ProcessedMessageDays)]);
        }
    }
}

/// <summary>Deletes old rows in small batches, so no delete holds many locks or grows the transaction log at once.</summary>
public sealed class RetentionCleaner(
    NotificationDbContext db, IOptionsMonitor<RetentionOptions> options, TimeProvider clock, ILogger<RetentionCleaner> logger)
{
    private static readonly (string Name, string Sql, Func<RetentionOptions, int> Days)[] Steps =
    [
        ("OutboxMessages", "DELETE TOP (@BatchSize) FROM dbo.OutboxMessages WHERE Status = 2 AND PublishedAtUtc < @Cutoff;",
            settings => settings.PublishedOutboxDays),
        ("ProcessedMessages", "DELETE TOP (@BatchSize) FROM dbo.ProcessedMessages WHERE ProcessedAtUtc < @Cutoff;",
            settings => settings.ProcessedMessageDays),
        ("NotificationDeliveryAttempts", "DELETE TOP (@BatchSize) FROM dbo.NotificationDeliveryAttempts WHERE StartedAtUtc < @Cutoff;",
            settings => settings.DeliveryAttemptDays),
        ("FailedMessages", "DELETE TOP (@BatchSize) FROM dbo.FailedMessages WHERE FailedAtUtc < @Cutoff;",
            settings => settings.FailedMessageDays),

        // Foreign keys cascade to contents, recipients, deliveries, attempts, device results and outbox rows.
        ("NotificationMessages", "DELETE TOP (@BatchSize) FROM dbo.NotificationMessages WHERE CreatedAtUtc < @Cutoff;",
            settings => settings.NotificationDays),
    ];

    /// <summary>Returns the number of rows deleted per table, or null when another instance is already cleaning.</summary>
    public async Task<IReadOnlyDictionary<string, int>?> CleanAsync(CancellationToken cancellationToken)
    {
        // An application lock belongs to the session, so the connection stays open until the work is finished.
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            var granted = (await db.Database.SqlQueryRaw<int>(
                """
                DECLARE @Result int;
                EXEC @Result = sp_getapplock @Resource = 'NotificationSystem.Retention', @LockMode = 'Exclusive',
                     @LockOwner = 'Session', @LockTimeout = 0;
                SELECT @Result AS Value;
                """).ToListAsync(cancellationToken)).Single();
            if (granted < 0)
            {
                return null;
            }

            try
            {
                return await DeleteAsync(cancellationToken);
            }
            finally
            {
                await db.Database.ExecuteSqlRawAsync(
                    "EXEC sp_releaseapplock @Resource = 'NotificationSystem.Retention', @LockOwner = 'Session';", CancellationToken.None);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private async Task<IReadOnlyDictionary<string, int>> DeleteAsync(CancellationToken cancellationToken)
    {
        var settings = options.CurrentValue;
        var now = clock.GetUtcNow().UtcDateTime;
        var totals = new Dictionary<string, int>();

        foreach (var (name, sql, days) in Steps)
        {
            var total = 0;
            int deleted;
            do
            {
                deleted = await db.Database.ExecuteSqlRawAsync(
                    sql,
                    [
                        new SqlParameter("@BatchSize", settings.BatchSize),
                        new SqlParameter("@Cutoff", System.Data.SqlDbType.DateTime2) { Value = now.AddDays(-days(settings)) },
                    ],
                    cancellationToken);
                total += deleted;
            }
            while (deleted == settings.BatchSize);

            totals[name] = total;
            if (total > 0)
            {
                logger.LogInformation("Retention removed {Count} rows from {Table}", total, name);
            }
        }

        return totals;
    }
}
