using System.ComponentModel.DataAnnotations;
using NotificationSystem.Domain.Configuration;

namespace NotificationSystem.Infrastructure.Messaging;

public sealed class RabbitMqOptions : IValidatableObject
{
    public const string SectionName = "RabbitMq";

    [Required] public string HostName { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    [Required] public string VirtualHost { get; set; } = "/";
    [Required] public string UserName { get; set; } = "";
    [Required] public string Password { get; set; } = "";
    public bool UseTls { get; set; }

    [Required] public string Exchange { get; set; } = "notifications.exchange";
    [Required] public string RetryExchange { get; set; } = "notifications.retry.exchange";
    [Required] public string DeadLetterExchange { get; set; } = "notifications.dlx";
    [Required] public string SignalRRoutingKey { get; set; } = "notifications.signalr";
    [Required] public string FcmRoutingKey { get; set; } = "notifications.fcm";

    /// <summary>
    /// The <c>x-max-priority</c> of the main queues. RabbitMQ keeps one sub-queue per level, so it should stay small.
    /// Changing it requires deleting the queue, because queue arguments cannot be changed.
    /// </summary>
    [Range(1, 9)] public byte MaximumPriority { get; set; } = 3;

    /// <summary>
    /// One retry queue exists per entry. Empty means the defaults: 5, 30, 120 and 600 seconds. Several tiers are needed
    /// because a queue expires messages only at its head, so a long delay would hold back shorter ones behind it.
    /// </summary>
    public List<int> RetryTiersSeconds { get; set; } = [];

    [Range(1, 365)] public int DeadLetterRetentionDays { get; set; } = 14;

    /// <summary>
    /// Unacknowledged messages the broker may hand to one consumer. A low value keeps more messages in the queue, where
    /// priority still matters; a high value favours throughput.
    /// </summary>
    [Range(1, 1000)] public ushort PrefetchCount { get; set; } = 16;

    /// <summary>Messages one process handles at the same time.</summary>
    [Range(1, 256)] public ushort ConsumerConcurrency { get; set; } = 8;

    [Range(1, 300)] public int ShutdownTimeoutSeconds { get; set; } = 25;

    public IReadOnlyList<TimeSpan> GetRetryTiers() =>
        [.. (RetryTiersSeconds.Count == 0 ? [5, 30, 120, 600] : RetryTiersSeconds).Distinct().Order().Select(seconds => TimeSpan.FromSeconds(seconds))];

    public ChannelTopology For(NotificationChannel channel) => new(channel switch
    {
        NotificationChannel.SignalR => SignalRRoutingKey,
        NotificationChannel.FCM => FcmRoutingKey,
        _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, "Not a single delivery channel."),
    });

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (RetryTiersSeconds.Any(seconds => seconds is < 1 or > 86_400))
        {
            yield return new ValidationResult("Retry tiers must be between 1 second and 1 day.", [nameof(RetryTiersSeconds)]);
        }

        if (PrefetchCount < ConsumerConcurrency)
        {
            yield return new ValidationResult("PrefetchCount below ConsumerConcurrency leaves handlers idle.", [nameof(PrefetchCount)]);
        }
    }
}

/// <summary>The names used by one delivery channel, all derived from its routing key.</summary>
public sealed record ChannelTopology(string RoutingKey)
{
    public string Queue => $"{RoutingKey}.queue";
    public string DeadLetterRoutingKey => $"{RoutingKey}.dead";
    public string DeadLetterQueue => $"{RoutingKey}.dlq";
    public string RetryRoutingKey(TimeSpan tier) => $"{RoutingKey}.retry.{(int)tier.TotalSeconds}s";
    public string RetryQueue(TimeSpan tier) => $"{RetryRoutingKey(tier)}.queue";
}
