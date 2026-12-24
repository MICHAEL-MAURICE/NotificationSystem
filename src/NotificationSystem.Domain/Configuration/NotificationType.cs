using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Ranking;

namespace NotificationSystem.Domain.Configuration;

/// <summary>A configurable kind of notification, for example <c>CommentCreated</c>.</summary>
public sealed class NotificationType
{
    private NotificationType() { }

    public Guid Id { get; private set; }
    public string Name { get; private set; } = null!;
    public string Description { get; private set; } = null!;
    public NotificationChannel SupportedChannels { get; private set; }
    public int BaseRankingScore { get; private set; }
    public bool IsActive { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    public static NotificationType Create(
        Guid id, string name, string description, NotificationChannel supportedChannels, int baseRankingScore, DateTime nowUtc)
    {
        var type = new NotificationType { Id = id, Name = name, IsActive = true, CreatedAtUtc = nowUtc };
        type.Update(description, supportedChannels, isActive: true, nowUtc);
        type.SetBaseRankingScore(baseRankingScore, nowUtc);
        return type;
    }

    public void Update(string description, NotificationChannel supportedChannels, bool isActive, DateTime nowUtc)
    {
        if (supportedChannels == NotificationChannel.None)
        {
            throw new DomainException("A notification type must support at least one channel.");
        }

        Description = description;
        SupportedChannels = supportedChannels;
        IsActive = isActive;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>Affects only notifications created afterwards: each notification keeps the score it was created with.</summary>
    public void SetBaseRankingScore(int score, DateTime nowUtc)
    {
        if (score is < RankingLimits.MinimumScore or > RankingLimits.MaximumScore)
        {
            throw new DomainException(
                $"The base ranking score must be between {RankingLimits.MinimumScore} and {RankingLimits.MaximumScore}.");
        }

        BaseRankingScore = score;
        UpdatedAtUtc = nowUtc;
    }
}
