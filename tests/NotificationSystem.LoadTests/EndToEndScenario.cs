using System.Diagnostics;
using System.Text;
using Microsoft.Data.SqlClient;
using NotificationSystem.Infrastructure.Messaging;
using RabbitMQ.Client;

namespace NotificationSystem.LoadTests;

/// <summary>
/// Sends mixed notifications through the running system and reads the recorded times from the database. With
/// <c>--rate 0</c> everything arrives as one burst, which builds the backlog that ranking needs to have an effect.
/// </summary>
public static class EndToEndScenario
{
    public static async Task RunAsync(Arguments arguments, Report report)
    {
        var notifications = arguments.Number("notifications", 2000);
        var (rate, recipients, devices) = (arguments.Number("rate", 0), arguments.Number("recipients", 1), arguments.Number("devices", 1));
        var concurrency = arguments.Number("concurrency", 16);
        var run = $"e2e-{Guid.NewGuid():N}"[..12];
        var users = Enumerable.Range(0, 50).Select(n => $"{run}-{n}").ToList();
        var expected = notifications * recipients * 2;

        using var api = new ApiClient(arguments.Api);
        await api.SignInAsync();
        await Parallel.ForEachAsync(users.SelectMany(user => Enumerable.Range(0, devices).Select(device => (user, device))),
            new ParallelOptions { MaxDegreeOfParallelism = concurrency },
            async (item, _) => await api.RegisterDeviceAsync(item.user, $"fake-{item.user}-{item.device}"));

        await using var sql = new SqlConnection(arguments.Sql);
        await sql.OpenAsync();
        var clock = Stopwatch.StartNew();
        var creation = Parallel.ForAsync(0, notifications, new ParallelOptions { MaxDegreeOfParallelism = concurrency }, async (i, _) =>
        {
            if (rate > 0 && TimeSpan.FromSeconds((double)i / rate) - clock.Elapsed is { Ticks: > 0 } early)
            {
                await Task.Delay(early, CancellationToken.None);
            }

            await api.CreateAsync(ApiClient.Types[i % ApiClient.Types.Length], [.. Enumerable.Range(0, recipients).Select(n => users[(i + n) % users.Count])]);
        });

        // Watch the backlog until everything has a final state.
        var creationSeconds = 0.0;
        var (largestBacklog, oldestAge, finished) = (0L, 0.0, 0L);
        while (finished < expected && clock.Elapsed < TimeSpan.FromMinutes(5))
        {
            await Task.Delay(250);
            if (creation.IsCompleted && creationSeconds == 0)
            {
                await creation;
                creationSeconds = clock.Elapsed.TotalSeconds;
            }

            var row = await QueryAsync(sql, run,
                """
                SELECT (SELECT COUNT_BIG(*) FROM dbo.OutboxMessages WITH (READCOMMITTEDLOCK) WHERE Status IN (0, 3)),
                       (SELECT COALESCE(DATEDIFF_BIG(MILLISECOND, MIN(CreatedAtUtc), SYSUTCDATETIME()) / 1000.0, 0) FROM dbo.OutboxMessages WHERE Status IN (0, 3)),
                       (SELECT COUNT_BIG(*) FROM dbo.NotificationDeliveries WHERE UserId LIKE @run AND Status IN (2, 3, 5, 6))
                """);
            (largestBacklog, oldestAge, finished) = (Math.Max(largestBacklog, (long)row[0][0]), Math.Max(oldestAge, Convert.ToDouble(row[0][1])), (long)row[0][2]);
        }

        await creation;
        await ReportAsync(sql, run, report, expected, notifications / creationSeconds, largestBacklog, oldestAge);
        if (arguments.Number("duplicates", 0) is > 0 and var duplicates)
        {
            await RepeatMessagesAsync(sql, run, report, arguments.Rabbit, duplicates);
        }
    }

    private static async Task ReportAsync(
        SqlConnection sql, string run, Report report, int expected, double creationRate, long largestBacklog, double oldestAge)
    {
        var total = (await QueryAsync(sql, run,
            """
            SELECT SUM(IIF(Status IN (2, 3), 1, 0)), SUM(IIF(Status = 5, 1, 0)), SUM(IIF(Status = 6, 1, 0)), SUM(IIF(AttemptCount > 1, 1, 0)),
                   DATEDIFF_BIG(MILLISECOND, MIN(CreatedAtUtc), MAX(CompletedAtUtc)) / 1000.0
            FROM dbo.NotificationDeliveries WHERE UserId LIKE @run
            """))[0];
        report.Table(
            ["Deliveries expected", "Succeeded", "Failed", "Skipped", "Needed a retry", "Notifications created/s", "Deliveries completed/s", "Largest backlog", "Oldest waiting s"],
            [[expected, total[0], total[1], total[2], total[3], creationRate, expected / Convert.ToDouble(total[4]), largestBacklog, oldestAge]]);

        var rows = await QueryAsync(sql, run,
            """
            SELECT m.BaseRankingScore, m.NotificationTypeName, CASE d.Channel WHEN 1 THEN 'SignalR' ELSE 'FCM' END,
                   DATEDIFF_BIG(MICROSECOND, o.CreatedAtUtc, o.PublishedAtUtc) / 1000.0, DATEDIFF_BIG(MICROSECOND, d.CreatedAtUtc, d.CompletedAtUtc) / 1000.0
            FROM dbo.NotificationDeliveries AS d
            JOIN dbo.NotificationMessages AS m ON m.Id = d.NotificationId
            JOIN dbo.OutboxMessages AS o ON o.NotificationDeliveryId = d.Id
            WHERE d.UserId LIKE @run AND d.CompletedAtUtc IS NOT NULL AND o.PublishedAtUtc IS NOT NULL
            """);
        report.Table(
            ["Score", "Type", "Channel", "In the outbox p50 ms", "p95 ms", "End to end p50 ms", "p95 ms", "p99 ms"],
            rows.GroupBy(row => (Score: (int)row[0], Type: (string)row[1], Channel: (string)row[2]))
                .OrderByDescending(group => group.Key.Score).ThenBy(group => group.Key.Channel)
                .Select(group =>
                {
                    var (waiting, complete) = (group.Select(row => Convert.ToDouble(row[3])).ToList(), group.Select(row => Convert.ToDouble(row[4])).ToList());
                    return new object[]
                    {
                        group.Key.Score, group.Key.Type, group.Key.Channel, waiting.Percentile(50), waiting.Percentile(95),
                        complete.Percentile(50), complete.Percentile(95), complete.Percentile(99),
                    };
                }));
    }

    /// <summary>Publishes messages again that were already delivered, and checks that nothing is delivered twice.</summary>
    private static async Task RepeatMessagesAsync(SqlConnection sql, string run, Report report, Uri rabbit, int count)
    {
        const string attempts =
            "SELECT COUNT_BIG(*) FROM dbo.NotificationDeliveryAttempts AS a JOIN dbo.NotificationDeliveries AS d ON d.Id = a.NotificationDeliveryId WHERE d.UserId LIKE @run";
        var before = (long)(await QueryAsync(sql, run, attempts))[0][0];
        var payloads = await QueryAsync(sql, run,
            $"SELECT TOP ({count}) o.Payload FROM dbo.OutboxMessages AS o JOIN dbo.NotificationDeliveries AS d ON d.Id = o.NotificationDeliveryId WHERE d.UserId LIKE @run AND d.Channel = 2");

        var options = new RabbitMqOptions();
        await using var connection = await new ConnectionFactory { Uri = rabbit }.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync(new CreateChannelOptions(true, true));
        var clock = Stopwatch.StartNew();
        foreach (var payload in payloads)
        {
            await channel.BasicPublishAsync(
                options.Exchange, options.FcmRoutingKey, mandatory: true, new BasicProperties { Persistent = true }, Encoding.UTF8.GetBytes((string)payload[0]));
        }

        while (await channel.MessageCountAsync(options.For(Domain.Configuration.NotificationChannel.FCM).Queue) > 0)
        {
            await Task.Delay(50);
        }

        var seconds = clock.Elapsed.TotalSeconds;
        await Task.Delay(2000); // the last ones are still being handled
        var extra = (long)(await QueryAsync(sql, run, attempts))[0][0] - before;
        report.Table(["Messages published again", "Handled/s", "Additional delivery attempts"], [[payloads.Count, payloads.Count / seconds, extra]]);
    }

    private static async Task<List<object[]>> QueryAsync(SqlConnection sql, string run, string query)
    {
        await using var command = new SqlCommand(query, sql) { CommandTimeout = 60 };
        command.Parameters.AddWithValue("@run", $"{run}-%");
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<object[]>();
        while (await reader.ReadAsync())
        {
            var values = new object[reader.FieldCount];
            reader.GetValues(values);
            rows.Add(values);
        }

        return rows;
    }
}
