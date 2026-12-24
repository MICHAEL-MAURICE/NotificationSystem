using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Common;
using NotificationSystem.Application.Diagnostics;
using NotificationSystem.Application.Outbox;
using NotificationSystem.Contracts.Messaging;
using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Messaging;
using NotificationSystem.Domain.Notifications;

namespace NotificationSystem.Application.Delivery;

/// <summary>What the transport must do with the broker message now that the result is safely stored.</summary>
public enum ProcessingOutcome
{
    /// <summary>Delivered. Acknowledge.</summary>
    Completed,

    /// <summary>Already handled earlier. Acknowledge.</summary>
    Duplicate,

    /// <summary>Failed for now. Send to a retry queue, then acknowledge.</summary>
    Retry,

    /// <summary>Another consumer is working on it. Send to a retry queue, then acknowledge.</summary>
    Deferred,

    /// <summary>Failed for good. Reject, which moves it to the dead-letter queue.</summary>
    DeadLetter,
}

public sealed record ProcessingResult(ProcessingOutcome Outcome, int Attempt = 0, TimeSpan Delay = default, string? Reason = null);

/// <summary>
/// The idempotent consumer. It claims the message in the inbox table, delivers it, and stores the result; only then
/// does the transport acknowledge. Database errors are not caught here, because without the database there is no safe
/// answer: the transport leaves the message unacknowledged.
/// </summary>
/// <remarks>
/// A crash between the provider call and the final save repeats the delivery. An external side effect cannot join a
/// SQL Server transaction, so this window can be made small but not removed.
/// </remarks>
public sealed class DeliveryProcessor(
    INotificationDbContext db,
    IInboxStore inbox,
    IChannelDeliveryHandler handler,
    IOptionsMonitor<DeliveryOptions> options,
    IFaultInjector faults,
    TimeProvider clock,
    ILogger<DeliveryProcessor> logger)
{
    public static string GetConsumerName(NotificationChannel channel) => $"{channel.ToString().ToLowerInvariant()}-delivery";

    public async Task<ProcessingResult> ProcessAsync(NotificationDeliveryMessage message, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var result = await ProcessCoreAsync(message, cancellationToken);
        NotificationDiagnostics.DeliveryProcessed(message.Channel, result.Outcome.ToString(), Stopwatch.GetElapsedTime(started));
        return result;
    }

    private async Task<ProcessingResult> ProcessCoreAsync(NotificationDeliveryMessage message, CancellationToken cancellationToken)
    {
        var claim = await inbox.TryClaimAsync(
            message.MessageId, GetConsumerName(handler.Channel), message.DeliveryId, Now,
            TimeSpan.FromSeconds(options.CurrentValue.LeaseSeconds), cancellationToken);

        switch (claim.Decision)
        {
            case ClaimDecision.AlreadySucceeded:
            case ClaimDecision.AlreadyFailed:
                NotificationDiagnostics.DuplicateDetected(message.Channel);
                logger.LogInformation("Duplicate message {MessageId} ignored ({Decision})", message.MessageId, claim.Decision);
                return new ProcessingResult(ProcessingOutcome.Duplicate);

            case ClaimDecision.InProgress:
                // Not acknowledged as a duplicate: if the current owner has crashed, this copy may be the only one left.
                NotificationDiagnostics.DuplicateDetected(message.Channel);
                return Defer(message, claim.LockedUntilUtc);
        }

        await faults.HitAsync(FaultPoint.ConsumerAfterClaim, cancellationToken);

        try
        {
            return await DeliverAsync(message, claim, cancellationToken);
        }
        catch (Exception exception) when (exception is LeaseLostException or ConflictException)
        {
            logger.LogWarning("Lease on message {MessageId} was lost; the new owner decides its result", message.MessageId);
            return Defer(message, lockedUntilUtc: null);
        }
    }

    private async Task<ProcessingResult> DeliverAsync(
        NotificationDeliveryMessage message, InboxClaim claim, CancellationToken cancellationToken)
    {
        var delivery = await db.NotificationDeliveries.SingleOrDefaultAsync(row => row.Id == message.DeliveryId, cancellationToken);
        if (delivery is null)
        {
            return await DeadLetterAsync(
                message, claim, null, FailureCategory.PermanentError, "DELIVERY_NOT_FOUND", "The delivery no longer exists.", cancellationToken);
        }

        if (delivery.Status.IsTerminal())
        {
            // The inbox row can be missing if retention removed it. The delivery itself is then the last safeguard.
            // A failed delivery must leave a failed inbox row, or a later replay would be mistaken for a duplicate.
            var recorded = delivery.Status == DeliveryStatus.Failed ? ProcessedMessageStatus.Failed : ProcessedMessageStatus.Succeeded;
            await db.SaveAtomicallyAsync(ct => inbox.CompleteAsync(claim, recorded, null, Now, ct), cancellationToken);
            NotificationDiagnostics.DuplicateDetected(message.Channel);
            return new ProcessingResult(ProcessingOutcome.Duplicate, claim.AttemptNumber);
        }

        delivery.BeginAttempt(Now);

        // A message that crashes its consumer every time never reaches the failure path below.
        if (claim.AttemptNumber > options.CurrentValue.MaximumAttempts)
        {
            return await DeadLetterAsync(
                message, claim, delivery, FailureCategory.RetriesExhausted, "ATTEMPTS_EXHAUSTED",
                "The consumer stopped during every attempt.", cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);

        var context = await LoadContextAsync(delivery, claim.AttemptNumber, cancellationToken);
        logger.LogInformation("Delivery {DeliveryId} attempt {Attempt} started", delivery.Id, claim.AttemptNumber);
        var startedAt = Now;
        var result = await CallChannelAsync(context, cancellationToken);
        RecordAttempt(context, result, startedAt);

        await faults.HitAsync(FaultPoint.ConsumerAfterDelivery, cancellationToken);

        return await SaveResultAsync(message, claim, delivery, result, cancellationToken);
    }

    private async Task<DeliveryContext> LoadContextAsync(NotificationDelivery delivery, int attemptNumber, CancellationToken cancellationToken) =>
        await db.NotificationContents.AsNoTracking()
            .Where(content => content.NotificationId == delivery.NotificationId && content.Channel == delivery.Channel)
            .Join(db.NotificationMessages, content => content.NotificationId, notification => notification.Id,
                (content, notification) => new DeliveryContext(
                    delivery.Id, notification.Id, delivery.UserId, notification.NotificationTypeName, content.Title, content.Body,
                    notification.CreatedAtUtc, attemptNumber))
            .SingleAsync(cancellationToken);

    private async Task<ChannelDeliveryResult> CallChannelAsync(DeliveryContext context, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.CurrentValue.ProviderTimeoutSeconds));
        try
        {
            return await handler.DeliverAsync(context, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ChannelDeliveryResult.Transient("PROVIDER_TIMEOUT", "The provider did not answer in time.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Delivery {DeliveryId} attempt {Attempt} threw", context.DeliveryId, context.AttemptNumber);
            return ChannelDeliveryResult.Transient(exception.GetType().Name, "The channel failed unexpectedly.");
        }
    }

    /// <summary>FCM records one attempt per device itself. This covers every other case, including unexpected errors.</summary>
    private void RecordAttempt(DeliveryContext context, ChannelDeliveryResult result, DateTime startedAt)
    {
        if (db.NotificationDeliveryAttempts.Local.Count > 0 || result is { Outcome: ChannelOutcome.Succeeded, SuccessStatus: DeliveryStatus.Skipped })
        {
            return;
        }

        var status = result.Outcome switch
        {
            ChannelOutcome.Succeeded => AttemptStatus.Succeeded,
            ChannelOutcome.TransientFailure => AttemptStatus.TransientFailure,
            _ => AttemptStatus.PermanentFailure,
        };
        db.NotificationDeliveryAttempts.Add(new NotificationDeliveryAttempt(
            SequentialGuid.Create(clock), context.DeliveryId, null, context.AttemptNumber, startedAt, Now, status, null,
            result.ErrorCode, result.Error));
    }

    private async Task<ProcessingResult> SaveResultAsync(
        NotificationDeliveryMessage message, InboxClaim claim, NotificationDelivery delivery, ChannelDeliveryResult result,
        CancellationToken cancellationToken)
    {
        var backoff = options.CurrentValue.ToBackoffPolicy();
        var exhausted = result.Outcome == ChannelOutcome.TransientFailure && backoff.IsExhausted(claim.AttemptNumber);

        if (exhausted && result.PartiallyAccepted)
        {
            // At least one device has the notification. Failing the whole delivery would invite a replay to all of them.
            CloseOutstandingDevices();
            result = ChannelDeliveryResult.Success(DeliveryStatus.ProviderAccepted, $"Some devices failed: {result.ErrorCode}");
            exhausted = false;
        }

        if (result.Outcome == ChannelOutcome.Succeeded)
        {
            delivery.Succeed(result.SuccessStatus, Now, result.Error);
            await db.SaveAtomicallyAsync(
                ct => inbox.CompleteAsync(claim, ProcessedMessageStatus.Succeeded, null, Now, ct), cancellationToken);
            NotificationDiagnostics.DeliverySucceeded(message.Channel, message.BrokerPriority, Now - message.CreatedAtUtc);
            logger.LogInformation("Delivery {DeliveryId} finished as {DeliveryStatus} on attempt {Attempt}",
                delivery.Id, delivery.Status, claim.AttemptNumber);
            return new ProcessingResult(ProcessingOutcome.Completed, claim.AttemptNumber);
        }

        if (result.Outcome == ChannelOutcome.TransientFailure && !exhausted)
        {
            var delay = backoff.GetDelay(claim.AttemptNumber);
            if (result.RetryAfter > delay)
            {
                delay = result.RetryAfter.Value;
            }

            delivery.ScheduleRetry(result.ErrorCode!, result.Error);
            await db.SaveAtomicallyAsync(
                ct => inbox.CompleteAsync(claim, ProcessedMessageStatus.RetryScheduled, result.ErrorCode, Now, ct), cancellationToken);
            logger.LogWarning("Delivery {DeliveryId} attempt {Attempt} failed with {ErrorCode}; retry in {Delay}",
                delivery.Id, claim.AttemptNumber, result.ErrorCode, delay);
            return new ProcessingResult(ProcessingOutcome.Retry, claim.AttemptNumber, delay, result.ErrorCode);
        }

        CloseOutstandingDevices();
        return await DeadLetterAsync(
            message, claim, delivery, exhausted ? FailureCategory.RetriesExhausted : FailureCategory.PermanentError,
            result.ErrorCode!, result.Error, cancellationToken);
    }

    private void CloseOutstandingDevices()
    {
        foreach (var device in db.NotificationDeviceDeliveries.Local)
        {
            device.GiveUp(Now);
        }
    }

    private async Task<ProcessingResult> DeadLetterAsync(
        NotificationDeliveryMessage message, InboxClaim claim, NotificationDelivery? delivery, FailureCategory category,
        string errorCode, string? error, CancellationToken cancellationToken)
    {
        delivery?.Fail(errorCode, error, Now);
        db.FailedMessages.Add(new FailedMessage(
            SequentialGuid.Create(clock), message.MessageId, delivery?.Id, FailureSource.Consumer, category, handler.Channel,
            MessageSerializer.Serialize(message), errorCode, error, claim.AttemptNumber, Now));
        await db.SaveAtomicallyAsync(
            ct => inbox.CompleteAsync(claim, ProcessedMessageStatus.Failed, errorCode, Now, ct), cancellationToken);
        logger.LogError("Message {MessageId} failed permanently after attempt {Attempt}: {Category} {ErrorCode}",
            message.MessageId, claim.AttemptNumber, category, errorCode);
        return new ProcessingResult(ProcessingOutcome.DeadLetter, claim.AttemptNumber, Reason: errorCode);
    }

    /// <summary>Records a message that could not even be parsed. It is kept for inspection and cannot be replayed.</summary>
    public async Task RecordInvalidMessageAsync(string body, string reason, CancellationToken cancellationToken)
    {
        db.FailedMessages.Add(new FailedMessage(
            SequentialGuid.Create(clock), null, null, FailureSource.Consumer, FailureCategory.InvalidContract, handler.Channel,
            body, "INVALID_CONTRACT", reason, attemptCount: 1, Now));
        await db.SaveChangesAsync(cancellationToken);
        NotificationDiagnostics.DeliveryProcessed(handler.Channel.ToString(), "InvalidContract", TimeSpan.Zero);
        logger.LogError("A message on the {Channel} queue has an invalid contract: {Reason}", handler.Channel, reason);
    }

    private ProcessingResult Defer(NotificationDeliveryMessage message, DateTime? lockedUntilUtc)
    {
        var remaining = lockedUntilUtc is { } until && until > Now ? until - Now : TimeSpan.Zero;
        var delay = remaining + TimeSpan.FromSeconds(1);
        logger.LogInformation("Message {MessageId} is being processed elsewhere; checking again in {Delay}", message.MessageId, delay);
        return new ProcessingResult(ProcessingOutcome.Deferred, Delay: delay, Reason: "IN_PROGRESS");
    }

    private DateTime Now => clock.GetUtcNow().UtcDateTime;
}
