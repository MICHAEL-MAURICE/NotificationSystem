using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NotificationSystem.Infrastructure.Persistence;

namespace NotificationSystem.LoadTests;

/// <summary>A separate database with a generated outbox. It is dropped afterwards; the normal database is not touched.</summary>
public sealed class OutboxLab : IAsyncDisposable
{
    private OutboxLab(string connectionString) => ConnectionString = connectionString;

    public string ConnectionString { get; }

    public static async Task<OutboxLab> CreateAsync(string connectionString)
    {
        var lab = new OutboxLab(new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "NotificationSystem_LoadTest" }.ConnectionString);
        await using var db = lab.OpenContext();
        await db.Database.EnsureDeletedAsync();
        await new DatabaseInitializer(db, TimeProvider.System, NullLogger<DatabaseInitializer>.Instance).InitializeAsync(CancellationToken.None);
        return lab;
    }

    public NotificationDbContext OpenContext() => new(new DbContextOptionsBuilder<NotificationDbContext>()
        .UseSqlServer(ConnectionString, sql => sql.CommandTimeout(300)).Options);

    /// <summary>Replaces the outbox with pending messages: two channels, the six default scores, ages up to two hours.</summary>
    public async Task SeedAsync(int messages)
    {
        await using var db = OpenContext();
        await db.Database.ExecuteSqlRawAsync(
            """
            TRUNCATE TABLE dbo.OutboxMessages;
            DECLARE @notification uniqueidentifier = (SELECT TOP (1) Id FROM dbo.NotificationMessages);
            DECLARE @delivery uniqueidentifier = (SELECT TOP (1) Id FROM dbo.NotificationDeliveries);
            IF @notification IS NULL
            BEGIN
                DECLARE @recipient uniqueidentifier = NEWID();
                SELECT @notification = NEWID(), @delivery = NEWID();
                INSERT dbo.NotificationMessages (Id, NotificationTypeId, NotificationTypeName, BaseRankingScore, Language, CorrelationId, CreatedBy, CreatedAtUtc)
                SELECT TOP (1) @notification, Id, Name, 50, 'en', 'load-test', 'load-test', SYSUTCDATETIME() FROM dbo.NotificationTypes;
                INSERT dbo.NotificationRecipients (Id, NotificationId, UserId, IsRead, CreatedAtUtc)
                VALUES (@recipient, @notification, 'load-test', 0, SYSUTCDATETIME());
                INSERT dbo.NotificationDeliveries (Id, NotificationId, NotificationRecipientId, UserId, Channel, Sequence, Status, AttemptCount, CreatedAtUtc)
                VALUES (@delivery, @notification, @recipient, 'load-test', 1, 1, 0, 0, SYSUTCDATETIME());
            END;

            WITH Numbers AS (
                SELECT TOP (@p0) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) AS N FROM sys.all_columns AS a CROSS JOIN sys.all_columns AS b),
            Rows AS (
                SELECT NEWID() AS Id, 1 + N % 2 AS Channel, CHOOSE(1 + N % 6, 20, 30, 50, 60, 80, 100) AS Score,
                       DATEADD(MILLISECOND, -CAST(N * 7200000.0 / @p0 AS int), SYSUTCDATETIME()) AS CreatedAtUtc
                FROM Numbers)
            INSERT dbo.OutboxMessages WITH (TABLOCK)
                (Id, NotificationId, NotificationDeliveryId, MessageType, Channel, Payload, BaseRankingScore, CorrelationId, CreatedAtUtc,
                 AvailableAtUtc, Status, AttemptCount)
            SELECT Id, @notification, @delivery, 'notification.delivery.requested', Channel,
                   CONCAT('{{"messageId":"', Id, '","notificationId":"', @notification, '","deliveryId":"', @delivery,
                          '","recipientId":"load-test","channel":"', IIF(Channel = 1, 'SignalR', 'FCM'),
                          '","notificationType":"LoadTest","baseRankingScore":', Score, ',"createdAtUtc":"', CONVERT(varchar(30), CreatedAtUtc, 126),
                          'Z","correlationId":"load-test","schemaVersion":1}}'),
                   Score, 'load-test', CreatedAtUtc, CreatedAtUtc, 0, 0
            FROM Rows;
            UPDATE STATISTICS dbo.OutboxMessages;
            """,
            messages);
    }

    public async ValueTask DisposeAsync()
    {
        await using var db = OpenContext();
        await db.Database.EnsureDeletedAsync();
    }
}
