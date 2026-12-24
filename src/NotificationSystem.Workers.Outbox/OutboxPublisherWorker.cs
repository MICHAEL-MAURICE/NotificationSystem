using Microsoft.Extensions.Options;
using NotificationSystem.Application.Outbox;

namespace NotificationSystem.Workers.Outbox;

/// <summary>
/// Polls the outbox and dispatches batches. Any number of instances can run: each claims different rows. The interval
/// applies only when there is nothing to do; while batches are full, the next one starts immediately.
/// </summary>
public sealed class OutboxPublisherWorker(
    IServiceScopeFactory scopes, IOptionsMonitor<OutboxOptions> options, TimeProvider clock, ILogger<OutboxPublisherWorker> logger)
    : BackgroundService
{
    private readonly string _workerId = $"{Environment.MachineName}/{Guid.NewGuid():N}"[..Math.Min(100, Environment.MachineName.Length + 33)];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Outbox publisher {WorkerId} started", _workerId);
        while (!stoppingToken.IsCancellationRequested)
        {
            var moreWork = false;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync(_workerId, stoppingToken);
                moreWork = result.BatchWasFull && result.Published > 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                // Usually SQL Server is unavailable. Anything claimed is recovered when its lease expires.
                logger.LogError(exception, "Dispatching a batch failed");
            }

            if (!moreWork)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(options.CurrentValue.PollingIntervalMilliseconds), clock, stoppingToken)
                    .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        logger.LogInformation("Outbox publisher {WorkerId} stopped", _workerId);
    }
}
