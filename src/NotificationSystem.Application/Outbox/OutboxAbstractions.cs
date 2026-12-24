using NotificationSystem.Contracts.Messaging;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Ranking;

namespace NotificationSystem.Application.Outbox;

public sealed record OutboxClaimRequest(
    string WorkerId, int BatchSize, NotificationChannel Channels, RankingPolicy Ranking, DateTime NowUtc, TimeSpan LeaseDuration);

public sealed record ClaimedOutboxMessage(
    Guid Id, Guid NotificationDeliveryId, NotificationChannel Channel, string Payload, int BaseRankingScore, int EffectiveScore,
    string CorrelationId, string? TraceParent, DateTime CreatedAtUtc, int AttemptCount);

public sealed record PublishedOutboxMessage(Guid Id, int RankingScore, byte Priority);

public sealed record OutboxRetry(Guid Id, DateTime AvailableAtUtc, string Error, bool CountsAsAttempt);

public sealed record OutboxState(long Backlog, DateTime? OldestCreatedAtUtc);

/// <summary>
/// Set-based outbox operations. Each one is a single short statement or transaction, so no database transaction is
/// ever open while RabbitMQ is being called.
/// </summary>
public interface IOutboxStore
{
    /// <summary>Ranks eligible messages, leases the best ones to the worker and returns them, best first.</summary>
    Task<IReadOnlyList<ClaimedOutboxMessage>> ClaimBatchAsync(OutboxClaimRequest request, CancellationToken cancellationToken);

    /// <summary>Makes messages available again whose worker stopped without finishing them.</summary>
    Task<int> RecoverExpiredLeasesAsync(DateTime nowUtc, CancellationToken cancellationToken);

    /// <summary>Only rows still leased to the worker change. Returns how many did.</summary>
    Task<int> MarkPublishedAsync(
        string workerId, IReadOnlyCollection<PublishedOutboxMessage> messages, DateTime nowUtc, CancellationToken cancellationToken);

    Task<int> ScheduleRetriesAsync(string workerId, IReadOnlyCollection<OutboxRetry> retries, CancellationToken cancellationToken);

    /// <summary>Terminal publishing failure: also fails the delivery and records a failed message, in one transaction.</summary>
    Task MarkFailedAsync(string workerId, ClaimedOutboxMessage message, string errorCode, string error, DateTime nowUtc, CancellationToken cancellationToken);

    Task<OutboxState> GetStateAsync(CancellationToken cancellationToken);
}

public enum PublishOutcome
{
    /// <summary>RabbitMQ took responsibility for the message.</summary>
    Confirmed,

    /// <summary>The exchange had no queue for the routing key.</summary>
    Unroutable,

    /// <summary>The broker refused the message.</summary>
    Rejected,

    /// <summary>No confirmation arrived in time. The message may or may not be in the queue.</summary>
    TimedOut,

    /// <summary>The connection failed. Not the message's fault, so it does not use up an attempt.</summary>
    BrokerUnavailable,
}

public sealed record PublishResult(PublishOutcome Outcome, string? Error = null)
{
    public static readonly PublishResult Confirmed = new(PublishOutcome.Confirmed);
}

public interface IMessagePublisher
{
    /// <summary>Publishes and waits for the broker's confirmation. Never throws for broker problems.</summary>
    Task<PublishResult> PublishAsync(NotificationDeliveryMessage message, string? traceParent, CancellationToken cancellationToken);

    /// <summary>
    /// The channels whose queues hold fewer than <paramref name="maximumQueueDepth"/> ready messages, or
    /// <see cref="NotificationChannel.None"/> when the broker cannot be reached.
    /// </summary>
    Task<NotificationChannel> GetAcceptingChannelsAsync(int maximumQueueDepth, CancellationToken cancellationToken);
}
