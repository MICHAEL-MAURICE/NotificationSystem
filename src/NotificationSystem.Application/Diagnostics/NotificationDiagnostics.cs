using System.Diagnostics;
using System.Diagnostics.Metrics;
using NotificationSystem.Domain.Configuration;

namespace NotificationSystem.Application.Diagnostics;

/// <summary>The trace source and the metrics of the notification pipeline.</summary>
public static class NotificationDiagnostics
{
    public const string Name = "NotificationSystem";

    public static readonly ActivitySource Source = new(Name);
    private static readonly Meter Meter = new(Name);

    private static readonly Counter<long> CreatedCounter = Meter.CreateCounter<long>(
        "notifications.created", "{notification}", "Notifications accepted by the API");
    private static readonly Counter<long> PublishedCounter = Meter.CreateCounter<long>(
        "outbox.published", "{message}", "Outbox messages confirmed by RabbitMQ");
    private static readonly Counter<long> PublishFailureCounter = Meter.CreateCounter<long>(
        "outbox.publish_failures", "{message}", "Publishing attempts that were not confirmed");
    private static readonly Counter<long> LeaseRecoveredCounter = Meter.CreateCounter<long>(
        "outbox.leases_recovered", "{message}", "Outbox messages taken back from a worker that stopped");
    private static readonly Histogram<double> ClaimDuration = Meter.CreateHistogram<double>(
        "outbox.claim.duration", "ms", "Time to rank and claim one batch");
    private static readonly Histogram<double> OutboxWait = Meter.CreateHistogram<double>(
        "outbox.wait.duration", "s", "Time from creation to confirmed publishing");
    private static readonly Histogram<long> AgingBonus = Meter.CreateHistogram<long>(
        "ranking.aging_bonus", "{point}", "Points added by aging at publishing time");
    private static readonly Counter<long> DeliveryCounter = Meter.CreateCounter<long>(
        "deliveries.processed", "{delivery}", "Finished processing attempts, by outcome");
    private static readonly Counter<long> DuplicateCounter = Meter.CreateCounter<long>(
        "deliveries.duplicates", "{message}", "Messages recognised as already handled");
    private static readonly Histogram<double> ProcessingDuration = Meter.CreateHistogram<double>(
        "deliveries.processing.duration", "ms", "Consumer processing time for one message");
    private static readonly Histogram<double> EndToEnd = Meter.CreateHistogram<double>(
        "deliveries.end_to_end.duration", "s", "Time from creation to a successful delivery status");

    private static long _backlog;
    private static double _oldestAgeSeconds;
    private static Measurement<long>[] _queueDepths = [];

    static NotificationDiagnostics()
    {
        Meter.CreateObservableGauge("outbox.backlog", () => Volatile.Read(ref _backlog), "{message}", "Messages waiting in the outbox");
        Meter.CreateObservableGauge("outbox.oldest.age", () => Volatile.Read(ref _oldestAgeSeconds), "s", "Age of the oldest waiting message");
        Meter.CreateObservableGauge("rabbitmq.queue.depth", () => Volatile.Read(ref _queueDepths), "{message}", "Ready messages per queue");
    }

    public static void NotificationCreated(string type) => CreatedCounter.Add(1, new KeyValuePair<string, object?>("type", type));

    public static void MessagePublished(NotificationChannel channel, byte priority, TimeSpan waited, long agingBonus)
    {
        var tags = new TagList { { "channel", channel.ToString() }, { "priority", (int)priority } };
        PublishedCounter.Add(1, tags);
        OutboxWait.Record(waited.TotalSeconds, tags);
        AgingBonus.Record(agingBonus, tags);
    }

    public static void PublishFailed(NotificationChannel channel, string reason) => PublishFailureCounter.Add(
        1, new KeyValuePair<string, object?>("channel", channel.ToString()), new KeyValuePair<string, object?>("reason", reason));

    public static void LeasesRecovered(int count) => LeaseRecoveredCounter.Add(count);

    public static void BatchClaimed(TimeSpan duration) => ClaimDuration.Record(duration.TotalMilliseconds);

    public static void DuplicateDetected(string channel) =>
        DuplicateCounter.Add(1, new KeyValuePair<string, object?>("channel", channel));

    public static void DeliveryProcessed(string channel, string outcome, TimeSpan duration)
    {
        var tags = new TagList { { "channel", channel }, { "outcome", outcome } };
        DeliveryCounter.Add(1, tags);
        ProcessingDuration.Record(duration.TotalMilliseconds, tags);
    }

    public static void DeliverySucceeded(string channel, int priority, TimeSpan sinceCreation) => EndToEnd.Record(
        Math.Max(0, sinceCreation.TotalSeconds),
        new KeyValuePair<string, object?>("channel", channel), new KeyValuePair<string, object?>("priority", priority));

    public static void SetOutboxState(long backlog, TimeSpan oldestAge)
    {
        Volatile.Write(ref _backlog, backlog);
        Volatile.Write(ref _oldestAgeSeconds, oldestAge.TotalSeconds);
    }

    public static void SetQueueDepths(IEnumerable<KeyValuePair<string, long>> depths) => Volatile.Write(
        ref _queueDepths, [.. depths.Select(depth => new Measurement<long>(depth.Value, new KeyValuePair<string, object?>("queue", depth.Key)))]);
}
