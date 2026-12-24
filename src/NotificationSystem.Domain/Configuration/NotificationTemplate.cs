namespace NotificationSystem.Domain.Configuration;

/// <summary>
/// One immutable version of the text for a (type, channel, language) combination. Editing a template creates a new
/// version, so a delivered notification can always be traced back to the exact text that produced it.
/// </summary>
public sealed class NotificationTemplate
{
    private NotificationTemplate() { }

    public Guid Id { get; private set; }
    public Guid NotificationTypeId { get; private set; }
    public NotificationType NotificationType { get; private set; } = null!;
    public NotificationChannel Channel { get; private set; }
    public string Language { get; private set; } = null!;
    public string TitleTemplate { get; private set; } = null!;
    public string BodyTemplate { get; private set; } = null!;
    public List<string> RequiredPlaceholders { get; private set; } = [];
    public int Version { get; private set; }
    public bool IsActive { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public static NotificationTemplate Create(
        Guid id, Guid notificationTypeId, NotificationChannel channel, string language,
        string titleTemplate, string bodyTemplate, IEnumerable<string> requiredPlaceholders, int version, DateTime nowUtc) => new()
        {
            Id = id,
            NotificationTypeId = notificationTypeId,
            Channel = channel,
            Language = NormalizeLanguage(language),
            TitleTemplate = titleTemplate,
            BodyTemplate = bodyTemplate,
            RequiredPlaceholders = [.. requiredPlaceholders.Distinct(StringComparer.Ordinal)],
            Version = version,
            IsActive = true,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
        };

    public NotificationTemplate CreateNextVersion(
        Guid id, string titleTemplate, string bodyTemplate, IEnumerable<string> requiredPlaceholders, int version, DateTime nowUtc) =>
        Create(id, NotificationTypeId, Channel, Language, titleTemplate, bodyTemplate, requiredPlaceholders, version, nowUtc);

    public void SetActive(bool isActive, DateTime nowUtc)
    {
        IsActive = isActive;
        UpdatedAtUtc = nowUtc;
    }

    public static string NormalizeLanguage(string language) => language.Trim().ToLowerInvariant();
}
