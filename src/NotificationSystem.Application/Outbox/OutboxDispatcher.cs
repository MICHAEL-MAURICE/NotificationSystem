using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Diagnostics;
using NotificationSystem.Application.Ranking;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Ranking;
using NotificationSystem.Domain.Reliability;

namespace NotificationSystem.Application.Outbox;

/// <param name="BatchWasFull">More work is probably waiting, so the caller should not pause.</param>
public sealed record DispatchResult(int Claimed, int Published, bool BatchWasFull)
{
    public static readonly DispatchResult Nothing = new(0, 0, false);
}

/// <summary>
/// Moves one batch from the outbox to RabbitMQ: recover, claim, publish, wait for confirmations, record the result.
/// A crash at any point leaves rows that are either still pending or leased; expired leases are recovered later. A
/// crash after publishing therefore causes a second publish, which the idempotent consumers absorb.
/// </summary>
public sealed class OutboxDispatcher(
    IOutboxStore store,
    IMessagePublisher publisher,
    IOptionsMonitor<OutboxOptions> outboxOptions,
    IOptionsMonitor<NotificationRankingOptions> rankingOptions,
    BrokerPriorityMap priorities,
    IFaultInjector faults,
    TimeProvider clock,
    ILogger<OutboxDispatcher> logger)
{
    /// <summary>Limits the final database writes, which must still happen during a shutdown.</summary>
    private static readonly TimeSpan PersistenceTimeout = TimeSpan.FromSeconds(15);

    public async Task<DispatchResult> DispatchBatchAsync(string workerId, CancellationToken stoppingToken)
    {
        var options = outboxOptions.CurrentValue;

        // Ask the broker first. While it is down nothing is claimed, so an outage never uses up retry attempts.
        var channels = await publisher.GetAcceptingChannelsAsync(options.MaximumQueueDepth, stoppingToken);
        if (channels == NotificationChannel.None)
        {
            return DispatchResult.Nothing;
        }

        await RecoverAbandonedAsync(stoppingToken);

        var claimed = await ClaimAsync(workerId, options, channels, stoppingToken);
        if (claimed.Count == 0)
        {
            return DispatchResult.Nothing;
        }

        await faults.HitAsync(FaultPoint.OutboxAfterClaim, stoppingToken);

        // From here on the batch is finished even if a shutdown starts: every step has its own time limit.
        var publishable = await FailExhaustedAsync(workerId, claimed, options);
        var outcomes = await PublishAsync(publishable, options);

        await faults.HitAsync(FaultPoint.OutboxAfterPublish, stoppingToken);

        var published = await SaveOutcomesAsync(workerId, outcomes, options);
        return new DispatchResult(claimed.Count, published, claimed.Count == options.BatchSize);
    }

    private async Task RecoverAbandonedAsync(CancellationToken cancellationToken)
    {
        var recovered = await store.RecoverExpiredLeasesAsync(Now, cancellationToken);
        if (recovered > 0)
        {
            NotificationDiagnostics.LeasesRecovered(recovered);
            logger.LogWarning("Recovered {Count} outbox messages from an expired lease", recovered);
        }
    }

    private async Task<IReadOnlyList<ClaimedOutboxMessage>> ClaimAsync(
        string workerId, OutboxOptions options, NotificationChannel channels, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var claimed = await store.ClaimBatchAsync(
            new OutboxClaimRequest(
                workerId, options.BatchSize, channels, rankingOptions.CurrentValue.ToPolicy(), Now,
                TimeSpan.FromSeconds(options.LockDurationSeconds)),
            cancellationToken);
        var elapsed = Stopwatch.GetElapsedTime(started);
        NotificationDiagnostics.BatchClaimed(elapsed);

        if (claimed.Count > 0)
        {
            logger.LogInformation(
                "Claimed {Count} outbox messages in {ElapsedMs:F1} ms; effective scores {HighestScore} to {LowestScore}",
                claimed.Count, elapsed.TotalMilliseconds, claimed[0].EffectiveScore, claimed[^1].EffectiveScore);
        }

        return claimed;
    }

    /// <summary>
    /// The attempt counter rises when a message is claimed. A message that crashes its worker every time never reaches
    /// the normal failure path, so its limit has to be checked here.
    /// </summary>
    private async Task<IReadOnlyList<ClaimedOutboxMessage>> FailExhaustedAsync(
        string workerId, IReadOnlyList<ClaimedOutboxMessage> claimed, OutboxOptions options)
    {
        var exhausted = claimed.Where(message => message.AttemptCount > options.MaximumRetryAttempts).ToList();
        foreach (var message in exhausted)
        {
            await FailAsync(workerId, message, "PUBLISH_ATTEMPTS_EXHAUSTED", "The worker stopped during every attempt.");
        }

        return exhausted.Count == 0 ? claimed : [.. claimed.Except(exhausted)];
    }

    private async Task<(ClaimedOutboxMessage Message, byte Priority, PublishResult Result)[]> PublishAsync(
        IReadOnlyList<ClaimedOutboxMessage> messages, OutboxOptions options)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(options.PublisherConfirmationTimeoutSeconds), clock);

        // Publishing starts in rank order; the confirmations are then awaited together rather than one round trip each.
        return await Task.WhenAll(messages.Select(async message =>
        {
            var priority = priorities.Map(message.EffectiveScore);
            var contract = MessageSerializer.Deserialize(message.Payload) with
            {
                EffectiveRankingScore = message.EffectiveScore,
                BrokerPriority = priority,
            };
            logger.LogDebug(
                "Outbox message {MessageId}: base {BaseRankingScore}, effective {EffectiveRankingScore}, broker priority {BrokerPriority}",
                message.Id, message.BaseRankingScore, message.EffectiveScore, priority);
            return (message, priority, await publisher.PublishAsync(contract, message.TraceParent, timeout.Token));
        }));
    }

    private async Task<int> SaveOutcomesAsync(
        string workerId, (ClaimedOutboxMessage Message, byte Priority, PublishResult Result)[] outcomes, OutboxOptions options)
    {
        using var timeout = new CancellationTokenSource(PersistenceTimeout);
        var now = Now;

        var confirmed = outcomes.Where(outcome => outcome.Result.Outcome == PublishOutcome.Confirmed).ToList();
        if (confirmed.Count > 0)
        {
            var updated = await store.MarkPublishedAsync(
                workerId,
                [.. confirmed.Select(outcome => new PublishedOutboxMessage(outcome.Message.Id, outcome.Message.EffectiveScore, outcome.Priority))],
                now, timeout.Token);
            if (updated < confirmed.Count)
            {
                logger.LogWarning("{Count} published messages were no longer leased to {WorkerId}; they may be published again",
                    confirmed.Count - updated, workerId);
            }

            foreach (var (message, priority, _) in confirmed)
            {
                NotificationDiagnostics.MessagePublished(
                    message.Channel, priority, now - message.CreatedAtUtc, Math.Max(0, message.EffectiveScore - message.BaseRankingScore));
            }

            logger.LogInformation("RabbitMQ confirmed {Count} messages", confirmed.Count);
        }

        await SaveFailuresAsync(workerId, [.. outcomes.Except(confirmed)], options, now, timeout.Token);
        return confirmed.Count;
    }

    private async Task SaveFailuresAsync(
        string workerId, IReadOnlyList<(ClaimedOutboxMessage Message, byte Priority, PublishResult Result)> failures,
        OutboxOptions options, DateTime now, CancellationToken cancellationToken)
    {
        var backoff = new BackoffPolicy(
            TimeSpan.FromSeconds(options.RetryBaseDelaySeconds), TimeSpan.FromSeconds(options.RetryMaximumDelaySeconds),
            options.MaximumRetryAttempts);
        var retries = new List<OutboxRetry>();

        foreach (var (message, _, result) in failures)
        {
            NotificationDiagnostics.PublishFailed(message.Channel, result.Outcome.ToString());
            var countsAsAttempt = result.Outcome != PublishOutcome.BrokerUnavailable;
            if (countsAsAttempt && backoff.IsExhausted(message.AttemptCount))
            {
                await FailAsync(workerId, message, $"PUBLISH_{result.Outcome.ToString().ToUpperInvariant()}", result.Error ?? "Unknown error");
                continue;
            }

            var delay = backoff.GetDelay(countsAsAttempt ? message.AttemptCount : 1);
            retries.Add(new OutboxRetry(message.Id, now + delay, $"{result.Outcome}: {result.Error}", countsAsAttempt));
            logger.LogWarning("Publishing {MessageId} failed ({Outcome}); retrying in {Delay}", message.Id, result.Outcome, delay);
        }

        if (retries.Count > 0)
        {
            await store.ScheduleRetriesAsync(workerId, retries, cancellationToken);
        }
    }

    private async Task FailAsync(string workerId, ClaimedOutboxMessage message, string errorCode, string error)
    {
        using var timeout = new CancellationTokenSource(PersistenceTimeout);
        await store.MarkFailedAsync(workerId, message, errorCode, error, Now, timeout.Token);
        logger.LogError("Outbox message {MessageId} failed permanently after {AttemptCount} attempts: {ErrorCode}",
            message.Id, message.AttemptCount, errorCode);
    }

    private DateTime Now => clock.GetUtcNow().UtcDateTime;
}
