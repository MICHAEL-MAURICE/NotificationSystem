using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using NotificationSystem.Application.Delivery;
using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Messaging;

namespace NotificationSystem.Infrastructure.Persistence;

/// <summary>
/// Claims messages with an INSERT that a unique index arbitrates, or an UPDATE that states the conditions for taking a
/// message over. Both are atomic, so two consumers holding the same message cannot both win.
/// </summary>
public sealed class InboxStore(NotificationDbContext db, TimeProvider clock) : IInboxStore
{
    public async Task<InboxClaim> TryClaimAsync(
        Guid messageId, string consumerName, Guid deliveryId, DateTime nowUtc, TimeSpan lease, CancellationToken cancellationToken)
    {
        var token = $"{Environment.MachineName}/{Guid.NewGuid():N}";
        var lockedUntil = nowUtc + lease;

        if (await TryInsertAsync(messageId, consumerName, deliveryId, token, nowUtc, lockedUntil, cancellationToken))
        {
            return new InboxClaim(ClaimDecision.Acquired, messageId, consumerName, token, 1, lockedUntil);
        }

        // The condition repeats ProcessedMessage.Decide: only a scheduled retry or an expired lease can be taken over.
        var attempts = await db.Database.SqlQueryRaw<int>(
            """
            UPDATE dbo.ProcessedMessages
            SET Status = 0, AttemptCount = AttemptCount + 1, LockOwner = @Token, LockedUntilUtc = @LockedUntil,
                ProcessingStartedAtUtc = @Now
            OUTPUT inserted.AttemptCount AS Value
            WHERE MessageId = @MessageId AND ConsumerName = @ConsumerName
              AND (Status = 3 OR (Status = 0 AND LockedUntilUtc <= @Now));
            """,
            new SqlParameter("@Token", token), Utc("@LockedUntil", lockedUntil), Utc("@Now", nowUtc),
            new SqlParameter("@MessageId", messageId), new SqlParameter("@ConsumerName", consumerName)).ToListAsync(cancellationToken);
        if (attempts.Count == 1)
        {
            return new InboxClaim(ClaimDecision.Acquired, messageId, consumerName, token, attempts[0], lockedUntil);
        }

        var row = await db.ProcessedMessages.AsNoTracking()
            .Where(row => row.MessageId == messageId && row.ConsumerName == consumerName)
            .Select(row => new { row.Status, row.AttemptCount, row.LockedUntilUtc })
            .SingleAsync(cancellationToken);

        // The row may have become available since the UPDATE. Reporting "in progress" is safe: the message is retried.
        var decision = ProcessedMessage.Decide(row.Status, row.LockedUntilUtc, nowUtc);
        return new InboxClaim(
            decision == ClaimDecision.Acquired ? ClaimDecision.InProgress : decision, messageId, consumerName, token, row.AttemptCount,
            row.LockedUntilUtc);
    }

    public async Task CompleteAsync(
        InboxClaim claim, ProcessedMessageStatus status, string? error, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var storedError = Truncation.Error(error);
        DateTime? processedAt = status is ProcessedMessageStatus.RetryScheduled ? null : nowUtc;

        // LockOwner is the fencing check. A consumer that stalled past its lease must not overwrite the new owner.
        var updated = await db.ProcessedMessages
            .Where(row => row.MessageId == claim.MessageId && row.ConsumerName == claim.ConsumerName
                && row.Status == ProcessedMessageStatus.Processing && row.LockOwner == claim.LockToken)
            .ExecuteUpdateAsync(
                set => set.SetProperty(row => row.Status, status)
                    .SetProperty(row => row.ProcessedAtUtc, processedAt)
                    .SetProperty(row => row.LastError, storedError)
                    .SetProperty(row => row.LockOwner, (string?)null)
                    .SetProperty(row => row.LockedUntilUtc, (DateTime?)null),
                cancellationToken);
        if (updated == 0)
        {
            throw new LeaseLostException(claim.MessageId);
        }
    }

    private async Task<bool> TryInsertAsync(
        Guid messageId, string consumerName, Guid deliveryId, string token, DateTime nowUtc, DateTime lockedUntil, CancellationToken cancellationToken)
    {
        try
        {
            // NOT EXISTS avoids an exception for ordinary duplicates. The unique index settles a genuine race.
            return await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO dbo.ProcessedMessages
                    (Id, MessageId, ConsumerName, NotificationDeliveryId, Status, AttemptCount, ProcessingStartedAtUtc, LockOwner, LockedUntilUtc)
                SELECT @Id, @MessageId, @ConsumerName, @DeliveryId, 0, 1, @Now, @Token, @LockedUntil
                WHERE NOT EXISTS (
                    SELECT 1 FROM dbo.ProcessedMessages WHERE MessageId = @MessageId AND ConsumerName = @ConsumerName);
                """,
                [
                    new SqlParameter("@Id", SequentialGuid.Create(clock)), new SqlParameter("@MessageId", messageId),
                    new SqlParameter("@ConsumerName", consumerName), new SqlParameter("@DeliveryId", deliveryId),
                    Utc("@Now", nowUtc), new SqlParameter("@Token", token), Utc("@LockedUntil", lockedUntil),
                ],
                cancellationToken) == 1;
        }
        catch (SqlException exception) when (exception.Number is 2601 or 2627)
        {
            return false;
        }
    }

    private static SqlParameter Utc(string name, DateTime value) => new(name, System.Data.SqlDbType.DateTime2) { Value = value };
}
