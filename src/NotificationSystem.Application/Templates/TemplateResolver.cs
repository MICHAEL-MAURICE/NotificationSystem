using NotificationSystem.Application.Common;
using NotificationSystem.Domain.Configuration;

namespace NotificationSystem.Application.Templates;

public static class TemplateResolver
{
    public const string DefaultLanguage = "en";

    /// <summary>The languages to try, best first: <c>ar-eg</c>, then <c>ar</c>, then the default.</summary>
    public static IReadOnlyList<string> GetFallbackChain(string? language)
    {
        var requested = NotificationTemplate.NormalizeLanguage(string.IsNullOrWhiteSpace(language) ? DefaultLanguage : language);
        return [.. new[] { requested, requested.Split('-')[0], DefaultLanguage }.Distinct()];
    }

    /// <summary>Picks the best active template for one channel.</summary>
    public static NotificationTemplate Resolve(
        IReadOnlyCollection<NotificationTemplate> candidates, NotificationChannel channel, string? language)
    {
        foreach (var candidateLanguage in GetFallbackChain(language))
        {
            var match = candidates
                .Where(template => template.IsActive && template.Channel == channel && template.Language == candidateLanguage)
                .MaxBy(template => template.Version);
            if (match is not null)
            {
                return match;
            }
        }

        throw new RequestValidationException("channels", $"No active {channel} template exists for language '{language}'.");
    }
}
