using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NotificationSystem.Application;
using NotificationSystem.Application.Outbox;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Infrastructure;
using NotificationSystem.Infrastructure.Messaging;
using RabbitMQ.Client;

namespace NotificationSystem.LoadTests;

/// <summary>
/// Runs the real dispatcher against a prepared backlog, with several publishers that have separate connections. Then
/// checks that every message was published exactly once: a double claim would appear as a surplus in the queues.
/// </summary>
public static class PublishScenario
{
    public static async Task RunAsync(Arguments arguments, Report report)
    {
        var messages = arguments.Number("messages", 20_000);
        var batch = arguments.Number("batch", 100);
        await using var lab = await OutboxLab.CreateAsync(arguments.Sql);
        var rows = new List<object[]>();
        foreach (var publishers in arguments.Numbers("publishers", 1, 2, 4))
        {
            await lab.SeedAsync(messages);
            rows.Add(await RunAsync(lab, arguments.Rabbit, publishers, messages, batch));
        }

        report.Table(["Publishers", "Messages", "Messages/s", "Batch p50 ms", "Batch p95 ms", "In the queues", "Published twice"], rows);
    }

    private static async Task<object[]> RunAsync(OutboxLab lab, Uri rabbit, int publishers, int messages, int batch)
    {
        var hosts = Enumerable.Range(0, publishers).Select(_ => CreateHost(lab.ConnectionString, rabbit, batch)).ToList();
        try
        {
            await PurgeAsync(hosts[0]);
            var batches = new System.Collections.Concurrent.ConcurrentBag<double>();
            var clock = Stopwatch.StartNew();
            await Task.WhenAll(hosts.Select(async (host, index) =>
            {
                while (true)
                {
                    await using var scope = host.Services.CreateAsyncScope();
                    var started = Stopwatch.GetTimestamp();
                    var result = await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync($"publisher-{index}", CancellationToken.None);
                    if (result.Claimed == 0)
                    {
                        break;
                    }

                    batches.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                }
            }));
            var seconds = clock.Elapsed.TotalSeconds;
            var queued = await PurgeAsync(hosts[0]);
            return [publishers, messages, messages / seconds, batches.Percentile(50), batches.Percentile(95), (int)queued, (int)queued - messages];
        }
        finally
        {
            await DeleteTopologyAsync(hosts[0]);
            foreach (var host in hosts)
            {
                await ((IAsyncDisposable)host).DisposeAsync();
            }
        }
    }

    private static IHost CreateHost(string connectionString, Uri rabbit, int batch)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = "Development" });
        var credentials = rabbit.UserInfo.Split(':');
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:NotificationDb"] = connectionString,
            ["Outbox:BatchSize"] = $"{batch}",
            ["Outbox:MaximumQueueDepth"] = "0", // nothing consumes these queues
            ["RabbitMq:HostName"] = rabbit.Host,
            ["RabbitMq:Port"] = $"{rabbit.Port}",
            ["RabbitMq:UserName"] = Uri.UnescapeDataString(credentials[0]),
            ["RabbitMq:Password"] = Uri.UnescapeDataString(credentials[1]),
            ["RabbitMq:Exchange"] = "loadtest.exchange", // separate from the real queues
            ["RabbitMq:RetryExchange"] = "loadtest.retry.exchange",
            ["RabbitMq:DeadLetterExchange"] = "loadtest.dlx",
            ["RabbitMq:SignalRRoutingKey"] = "loadtest.signalr",
            ["RabbitMq:FcmRoutingKey"] = "loadtest.fcm",
        });
        builder.Services.AddLogging();
        builder.Services.AddApplication(builder.Configuration);
        builder.Services.AddPersistence(builder.Configuration);
        builder.Services.AddRabbitMq(builder.Configuration);
        builder.Services.AddOutboxDispatching(builder.Configuration);
        return builder.Build();
    }

    private static async Task<uint> PurgeAsync(IHost host)
    {
        await using var channel = await OpenChannelAsync(host);
        var options = Options(host);
        uint removed = 0;
        foreach (var target in NotificationChannelExtensions.All)
        {
            removed += await channel.QueuePurgeAsync(options.For(target).Queue);
        }

        return removed;
    }

    private static async Task DeleteTopologyAsync(IHost host)
    {
        await using var channel = await OpenChannelAsync(host);
        var options = Options(host);
        foreach (var names in NotificationChannelExtensions.All.Select(options.For))
        {
            foreach (var queue in options.GetRetryTiers().Select(names.RetryQueue).Append(names.Queue).Append(names.DeadLetterQueue))
            {
                await channel.QueueDeleteAsync(queue);
            }
        }

        foreach (var exchange in new[] { options.Exchange, options.RetryExchange, options.DeadLetterExchange })
        {
            await channel.ExchangeDeleteAsync(exchange);
        }
    }

    private static async Task<IChannel> OpenChannelAsync(IHost host)
    {
        var connection = await host.Services.GetRequiredService<RabbitMqConnection>().GetAsync(CancellationToken.None);
        var channel = await connection.CreateChannelAsync();
        await host.Services.GetRequiredService<RabbitMqTopology>().DeclareAsync(channel, CancellationToken.None);
        return channel;
    }

    private static RabbitMqOptions Options(IHost host) =>
        host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<RabbitMqOptions>>().Value;
}
