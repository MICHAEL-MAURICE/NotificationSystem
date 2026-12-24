namespace NotificationSystem.Contracts.Messaging;

/// <summary>
/// The integration message published to RabbitMQ. It carries identifiers and ranking data only: the text and the
/// device tokens stay in SQL Server and are read by the consumer.
/// </summary>
public sealed record NotificationDeliveryMessage
{
    public const string MessageType = "notification.delivery.requested";
    public const int CurrentSchemaVersion = 1;

    /// <summary>The outbox message identifier. Stable across publishing retries, broker redeliveries and replays.</summary>
    public required Guid MessageId { get; init; }
    public required Guid NotificationId { get; init; }
    public required Guid DeliveryId { get; init; }
    public required string RecipientId { get; init; }

    /// <summary><c>SignalR</c> or <c>FCM</c>.</summary>
    public required string Channel { get; init; }
    public required string NotificationType { get; init; }
    public required int BaseRankingScore { get; init; }

    /// <summary>Set by the publisher at the moment of publishing. Zero while the message waits in the outbox.</summary>
    public int EffectiveRankingScore { get; init; }

    /// <summary>Set by the publisher together with the AMQP priority property.</summary>
    public int BrokerPriority { get; init; }
    public required DateTime CreatedAtUtc { get; init; }
    public required string CorrelationId { get; init; }
    public required int SchemaVersion { get; init; }
}

/// <summary>AMQP header names. Headers never contain recipient identifiers, message text or device tokens.</summary>
public static class MessageHeaders
{
    public const string SchemaVersion = "x-schema-version";
    public const string Channel = "x-notification-channel";
    public const string NotificationType = "x-notification-type";
    public const string EffectiveRankingScore = "x-effective-ranking-score";
    public const string Attempt = "x-attempt";
    public const string RetryReason = "x-retry-reason";
    public const string TraceParent = "traceparent";
}
