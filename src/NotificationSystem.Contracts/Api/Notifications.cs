namespace NotificationSystem.Contracts.Api;

public sealed record CreateNotificationRequest(
    string NotificationType,
    IReadOnlyList<string> RecipientIds,
    IReadOnlyList<string> Channels,
    string? Language,
    IReadOnlyDictionary<string, string>? Placeholders);

/// <param name="Duplicate">True when an earlier request with the same idempotency key created this notification.</param>
public sealed record CreateNotificationResponse(Guid NotificationId, string Status, bool Duplicate);

public sealed record InboxItem(
    Guid Id, string Type, string Title, string Body, bool IsRead, DateTime? ReadAtUtc, DateTime CreatedAtUtc);

public sealed record CursorPage<T>(IReadOnlyList<T> Items, string? NextCursor);

public sealed record UnreadCountResponse(int Count);

public sealed record MarkAllReadResponse(int Updated);
