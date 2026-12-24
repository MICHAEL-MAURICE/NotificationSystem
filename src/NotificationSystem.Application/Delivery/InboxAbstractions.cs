using NotificationSystem.Domain.Messaging;

namespace NotificationSystem.Application.Delivery;

/// <param name="LockToken">Must accompany every later write, which is how a consumer that lost its lease is stopped.</param>
public sealed record InboxClaim(
    ClaimDecision Decision, Guid MessageId, string ConsumerName, string LockToken, int AttemptNumber, DateTime? LockedUntilUtc);

/// <summary>The persistent idempotency store. Correctness rests on a unique index and atomic statements, not on memory.</summary>
public interface IInboxStore
{
    Task<InboxClaim> TryClaimAsync(
        Guid messageId, string consumerName, Guid deliveryId, DateTime nowUtc, TimeSpan lease, CancellationToken cancellationToken);

    /// <summary>
    /// Releases the claim with its result. Call it inside <c>SaveAtomicallyAsync</c>, so that it commits together with
    /// the delivery status.
    /// </summary>
    /// <exception cref="LeaseLostException">Another consumer has taken the message over.</exception>
    Task CompleteAsync(InboxClaim claim, ProcessedMessageStatus status, string? error, DateTime nowUtc, CancellationToken cancellationToken);
}

public sealed class LeaseLostException(Guid messageId) : Exception($"The lease on message {messageId} was lost.");
