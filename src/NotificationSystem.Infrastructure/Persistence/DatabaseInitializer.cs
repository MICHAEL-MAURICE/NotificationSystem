using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Configuration;

namespace NotificationSystem.Infrastructure.Persistence;

/// <summary>
/// Applies migrations and adds the default configuration. Runs as a separate one-shot step, so application processes
/// need no permission to change the schema and never race each other to do it.
/// </summary>
public sealed class DatabaseInitializer(NotificationDbContext db, TimeProvider clock, ILogger<DatabaseInitializer> logger)
{
    private const int MaximumAttempts = 30;

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.Database.MigrateAsync(cancellationToken);
                break;
            }
            catch (SqlException exception) when (attempt < MaximumAttempts)
            {
                logger.LogWarning("SQL Server is not ready (attempt {Attempt}): {Error}", attempt, exception.Message);
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
        }

        await SeedAsync(cancellationToken);
        logger.LogInformation("The database is up to date");
    }

    /// <summary>Adds only what is missing, so an administrator's changes are never overwritten.</summary>
    private async Task SeedAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var existing = await db.NotificationTypes.Select(type => type.Name).ToListAsync(cancellationToken);
        const NotificationChannel both = NotificationChannel.SignalR | NotificationChannel.FCM;

        foreach (var seed in Seeds.Where(seed => !existing.Contains(seed.Name)))
        {
            var type = NotificationType.Create(SequentialGuid.Create(clock), seed.Name, seed.Description, both, seed.Score, now);
            db.NotificationTypes.Add(type);

            foreach (var channel in NotificationChannelExtensions.All)
            {
                foreach (var (language, title, body) in new[] { ("en", seed.EnglishTitle, seed.EnglishBody), ("ar", seed.ArabicTitle, seed.ArabicBody) })
                {
                    db.NotificationTemplates.Add(NotificationTemplate.Create(
                        SequentialGuid.Create(clock), type.Id, channel, language, title, body, seed.Placeholders, version: 1, now));
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private sealed record Seed(
        string Name, int Score, string Description, string EnglishTitle, string EnglishBody, string ArabicTitle, string ArabicBody,
        string[] Placeholders);

    private static readonly Seed[] Seeds =
    [
        new("SecurityAlert", 100, "Sign-ins and account changes that need immediate attention.",
            "Security alert", "New sign-in from {Location} on {DeviceName}.",
            "تنبيه أمني", "تسجيل دخول جديد من {Location} على {DeviceName}.", ["Location", "DeviceName"]),
        new("ImportantAnnouncement", 80, "Announcements that every user should see.",
            "Announcement: {Subject}", "{Message}", "إعلان: {Subject}", "{Message}", ["Subject", "Message"]),
        new("MentionCreated", 60, "Someone mentioned the user.",
            "You were mentioned", "{SenderName} mentioned you in {PostTitle}",
            "تمت الإشارة إليك", "أشار إليك {SenderName} في {PostTitle}", ["SenderName", "PostTitle"]),
        new("CommentCreated", 50, "Someone commented on the user's post.",
            "New comment", "{SenderName} commented on your post: {PostTitle}",
            "تعليق جديد", "علّق {SenderName} على منشورك: {PostTitle}", ["SenderName", "PostTitle"]),
        new("SystemNotification", 30, "General information from the platform.",
            "{Subject}", "{Message}", "{Subject}", "{Message}", ["Subject", "Message"]),
        new("LikeReceived", 20, "Someone liked the user's post.",
            "New like", "{SenderName} liked your post: {PostTitle}",
            "إعجاب جديد", "أعجب {SenderName} بمنشورك: {PostTitle}", ["SenderName", "PostTitle"]),
    ];
}
