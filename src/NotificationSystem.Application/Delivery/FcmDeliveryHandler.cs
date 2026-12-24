using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Devices;
using NotificationSystem.Domain.Notifications;

namespace NotificationSystem.Application.Delivery;

/// <summary>Sends one notification to all of a user's devices and tracks every device separately.</summary>
public sealed class FcmDeliveryHandler(
    INotificationDbContext db, IPushNotificationProvider provider, TimeProvider clock, ILogger<FcmDeliveryHandler> logger)
    : IChannelDeliveryHandler
{
    public NotificationChannel Channel => NotificationChannel.FCM;

    public async Task<ChannelDeliveryResult> DeliverAsync(DeliveryContext context, CancellationToken cancellationToken)
    {
        var devices = await db.Devices.Where(device => device.UserId == context.UserId && device.IsActive)
            .ToDictionaryAsync(device => device.Id, cancellationToken);
        var states = await db.NotificationDeviceDeliveries.Where(state => state.NotificationDeliveryId == context.DeliveryId)
            .ToListAsync(cancellationToken);

        foreach (var device in devices.Values.ExceptBy(states.Select(state => state.DeviceId), device => device.Id).ToList())
        {
            var state = new NotificationDeviceDelivery(SequentialGuid.Create(clock), context.DeliveryId, device.Id, Now);
            db.NotificationDeviceDeliveries.Add(state);
            states.Add(state);
        }

        if (states.Count == 0)
        {
            return ChannelDeliveryResult.Success(DeliveryStatus.Skipped, "The user has no active device.");
        }

        // A device that signed out or moved to another user since the last attempt must not receive this message.
        foreach (var state in states.Where(state => state.IsOutstanding && !devices.ContainsKey(state.DeviceId)))
        {
            state.Record(DeviceDeliveryStatus.Failed, null, "DEVICE_NO_LONGER_ACTIVE", Now);
        }

        var outstanding = states.Where(state => state.IsOutstanding).ToDictionary(state => state.DeviceId);
        if (outstanding.Count == 0)
        {
            return Summarize(states, []);
        }

        var startedAt = Now;
        var results = await provider.SendAsync(
            new PushContent(context.NotificationId, context.DeliveryId, context.NotificationType, context.Title, context.Body),
            [.. outstanding.Keys.Select(id => new PushTarget(id, devices[id].DeviceToken))],
            cancellationToken);

        foreach (var result in results)
        {
            Record(context, outstanding[result.DeviceId], devices[result.DeviceId], result, startedAt);
        }

        return Summarize(states, results);
    }

    private void Record(DeliveryContext context, NotificationDeviceDelivery state, Device device, PushResult result, DateTime startedAt)
    {
        var (deviceStatus, attemptStatus) = result.Outcome switch
        {
            PushOutcome.Accepted => (DeviceDeliveryStatus.Accepted, AttemptStatus.Succeeded),
            PushOutcome.Transient or PushOutcome.RateLimited => (DeviceDeliveryStatus.RetryScheduled, AttemptStatus.TransientFailure),
            PushOutcome.InvalidToken => (DeviceDeliveryStatus.InvalidToken, AttemptStatus.PermanentFailure),
            _ => (DeviceDeliveryStatus.Failed, AttemptStatus.PermanentFailure),
        };

        state.Record(deviceStatus, result.ProviderMessageId, result.ErrorCode, Now);
        db.NotificationDeliveryAttempts.Add(new NotificationDeliveryAttempt(
            SequentialGuid.Create(clock), context.DeliveryId, device.Id, context.AttemptNumber, startedAt, Now, attemptStatus,
            result.ProviderMessageId, result.ErrorCode, result.Error));

        if (result.Outcome == PushOutcome.InvalidToken)
        {
            device.Deactivate(result.ErrorCode ?? "InvalidToken", Now);
            logger.LogWarning("Device {DeviceId} deactivated because its token is invalid ({ErrorCode})", device.Id, result.ErrorCode);
        }
    }

    /// <summary>
    /// Any device still worth retrying keeps the delivery open. Otherwise one accepting device is enough for success,
    /// and only a delivery that reached nobody fails.
    /// </summary>
    private static ChannelDeliveryResult Summarize(IReadOnlyCollection<NotificationDeviceDelivery> states, IReadOnlyCollection<PushResult> results)
    {
        var accepted = states.Count(state => state.Status == DeviceDeliveryStatus.Accepted);
        var outstanding = states.Count(state => state.IsOutstanding);

        if (outstanding > 0)
        {
            var retryable = results.Where(result => result.Outcome is PushOutcome.Transient or PushOutcome.RateLimited).ToList();
            return ChannelDeliveryResult.Transient(
                retryable.FirstOrDefault()?.ErrorCode ?? "TRANSIENT",
                $"{outstanding} of {states.Count} devices must be retried.",
                retryable.Max(result => result.RetryAfter),
                partiallyAccepted: accepted > 0);
        }

        if (accepted > 0)
        {
            return ChannelDeliveryResult.Success(
                DeliveryStatus.ProviderAccepted, accepted == states.Count ? null : $"{accepted} of {states.Count} devices accepted.");
        }

        var code = states.All(state => state.Status == DeviceDeliveryStatus.InvalidToken) ? "ALL_TOKENS_INVALID" : "ALL_DEVICES_FAILED";
        return ChannelDeliveryResult.Permanent(code, $"No device accepted the message ({states.Count} tried).");
    }

    private DateTime Now => clock.GetUtcNow().UtcDateTime;
}
