using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Configuration;

namespace NotificationSystem.Domain.Notifications;

/// <summary>
/// The notification itself, shared by all of its recipients. The base ranking score and the rendered text are
/// snapshots, so later configuration changes never alter an existing notification.
/// </summary>
public sealed class NotificationMessage
{
    private readonly List<NotificationContent> _contents = [];
    private readonly List<NotificationRecipient> _recipients = [];

    private NotificationMessage() { }

    public Guid Id { get; private set; }
    public Guid NotificationTypeId { get; private set; }
    public string NotificationTypeName { get; private set; } = null!;
    public int BaseRankingScore { get; private set; }
    public string Language { get; private set; } = null!;
    public string CorrelationId { get; private set; } = null!;
    public string CreatedBy { get; private set; } = null!;
    public string? IdempotencyKey { get; private set; }
    public string? RequestHash { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    public IReadOnlyCollection<NotificationContent> Contents => _contents;
    public IReadOnlyCollection<NotificationRecipient> Recipients => _recipients;

    public static NotificationMessage Create(
        Guid id, NotificationType type, string language, string correlationId, string createdBy,
        string? idempotencyKey, string? requestHash, DateTime nowUtc) => new()
        {
            Id = id,
            NotificationTypeId = type.Id,
            NotificationTypeName = type.Name,
            BaseRankingScore = type.BaseRankingScore,
            Language = NotificationTemplate.NormalizeLanguage(language),
            CorrelationId = correlationId,
            CreatedBy = createdBy,
            IdempotencyKey = idempotencyKey,
            RequestHash = idempotencyKey is null ? null : requestHash,
            CreatedAtUtc = nowUtc,
        };

    public void AddContent(NotificationTemplate template, string title, string body)
    {
        if (_contents.Any(content => content.Channel == template.Channel))
        {
            throw new DomainException($"Channel {template.Channel} already has content.");
        }

        _contents.Add(new NotificationContent(Id, template.Channel, title, body, template.Id, template.Version));
    }

    /// <summary>Adds a recipient with one independent delivery for every channel that has content.</summary>
    public NotificationRecipient AddRecipient(string userId, Func<Guid> newId)
    {
        if (_recipients.Any(existing => existing.UserId == userId))
        {
            throw new DomainException("A recipient can be added only once.");
        }

        var recipient = new NotificationRecipient(newId(), Id, userId, CreatedAtUtc);
        foreach (var content in _contents.OrderBy(content => content.Channel))
        {
            recipient.AddDelivery(newId(), content.Channel, CreatedAtUtc);
        }

        _recipients.Add(recipient);
        return recipient;
    }
}

/// <summary>The rendered text for one channel. Stored once per notification, not once per recipient.</summary>
public sealed class NotificationContent
{
    private NotificationContent() { }

    internal NotificationContent(
        Guid notificationId, NotificationChannel channel, string title, string body, Guid templateId, int templateVersion)
    {
        NotificationId = notificationId;
        Channel = channel;
        Title = title;
        Body = body;
        TemplateId = templateId;
        TemplateVersion = templateVersion;
    }

    public Guid NotificationId { get; private set; }
    public NotificationChannel Channel { get; private set; }
    public string Title { get; private set; } = null!;
    public string Body { get; private set; } = null!;
    public Guid TemplateId { get; private set; }
    public int TemplateVersion { get; private set; }
}
