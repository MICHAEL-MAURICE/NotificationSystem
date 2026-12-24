namespace NotificationSystem.Contracts.Api;

public sealed record NotificationTypeResponse(
    Guid Id, string Name, string Description, IReadOnlyList<string> SupportedChannels, int BaseRankingScore, bool IsActive,
    DateTime CreatedAtUtc, DateTime UpdatedAtUtc);

public sealed record CreateNotificationTypeRequest(
    string Name, string Description, IReadOnlyList<string> SupportedChannels, int BaseRankingScore);

public sealed record UpdateNotificationTypeRequest(string Description, IReadOnlyList<string> SupportedChannels, bool IsActive);

public sealed record UpdateRankingRequest(int BaseRankingScore);

public sealed record TemplateResponse(
    Guid Id, string NotificationType, string Channel, string Language, string TitleTemplate, string BodyTemplate,
    IReadOnlyList<string> RequiredPlaceholders, int Version, bool IsActive, DateTime CreatedAtUtc, DateTime UpdatedAtUtc);

public sealed record CreateTemplateRequest(
    string NotificationType, string Channel, string Language, string TitleTemplate, string BodyTemplate,
    IReadOnlyList<string> RequiredPlaceholders);

public sealed record UpdateTemplateRequest(
    string TitleTemplate, string BodyTemplate, IReadOnlyList<string> RequiredPlaceholders, bool IsActive);

public sealed record NotificationDeliveriesResponse(
    Guid NotificationId, string Type, int BaseRankingScore, string CorrelationId, DateTime CreatedAtUtc, string OverallStatus,
    IReadOnlyList<DeliveryResponse> Deliveries);

public sealed record DeliveryResponse(
    Guid Id, string RecipientId, string Channel, int Sequence, string Status, int AttemptCount, DateTime CreatedAtUtc,
    DateTime? CompletedAtUtc, string? ErrorCode, string? Error, OutboxSummary? Outbox,
    IReadOnlyList<DeviceDeliveryResponse> Devices, IReadOnlyList<DeliveryAttemptResponse> Attempts);

public sealed record OutboxSummary(
    Guid MessageId, string Status, int AttemptCount, DateTime? PublishedAtUtc, int? PublishedRankingScore, int? PublishedPriority);

public sealed record DeviceDeliveryResponse(
    Guid DeviceId, string Status, int AttemptCount, string? ProviderMessageId, string? ErrorCode);

public sealed record DeliveryAttemptResponse(
    int AttemptNumber, Guid? DeviceId, string Status, DateTime StartedAtUtc, DateTime CompletedAtUtc, string? ProviderMessageId,
    string? ErrorCode, string? ErrorMessage);

public sealed record OutboxMessageResponse(
    Guid Id, Guid NotificationId, Guid DeliveryId, string Channel, string Status, int BaseRankingScore, int EffectiveRankingScore,
    int AttemptCount, DateTime CreatedAtUtc, DateTime AvailableAtUtc, DateTime? PublishedAtUtc, int? PublishedPriority,
    string? LockOwner, DateTime? LockedUntilUtc, string? LastError);

public sealed record FailedMessageResponse(
    Guid Id, Guid? MessageId, Guid? DeliveryId, string Source, string Category, string Channel, string ErrorCode, string? Error,
    int AttemptCount, DateTime FailedAtUtc, DateTime? ReplayedAtUtc, string? ReplayedBy, bool CanReplay, string Payload);

public sealed record ReplayResponse(Guid MessageId, Guid DeliveryId);

public sealed record RedeliverResponse(Guid MessageId, Guid DeliveryId, int Sequence);
