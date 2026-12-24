using Microsoft.Extensions.Options;
using NotificationSystem.Application.Diagnostics;
using NotificationSystem.Application.Outbox;
using NotificationSystem.Infrastructure.Messaging;
using NotificationSystem.Infrastructure.Persistence;

namespace NotificationSystem.Workers.Outbox;

/// <summary>Measures the backlog and the queues for the gauges in <see cref="NotificationDiagnostics"/>.</summary>
public sealed class BacklogMonitor(IServiceScopeFactory scopes, QueueDepthReader queues, TimeProvider clock, ILogger<BacklogMonitor> logger)
    : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var state = await scope.ServiceProvider.GetRequiredService<IOutboxStore>().GetStateAsync(stoppingToken);
                var age = state.OldestCreatedAtUtc is { } oldest ? clock.GetUtcNow().UtcDateTime - oldest : TimeSpan.Zero;
                NotificationDiagnostics.SetOutboxState(state.Backlog, age);
                NotificationDiagnostics.SetQueueDepths(await queues.ReadAsync(stoppingToken));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning("The backlog could not be measured: {Error}", exception.Message);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

/// <summary>Runs the retention clean-up periodically. An application lock lets only one instance do it at a time.</summary>
public sealed class RetentionWorker(
    IServiceScopeFactory scopes, IOptionsMonitor<RetentionOptions> options, TimeProvider clock, ILogger<RetentionWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMinutes(options.CurrentValue.IntervalMinutes), clock, stoppingToken);
            if (!options.CurrentValue.Enabled)
            {
                continue;
            }

            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<RetentionCleaner>().CleanAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Retention failed; it runs again after the next interval");
            }
        }
    }
}
