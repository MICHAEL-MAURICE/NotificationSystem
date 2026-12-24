using System.Text.RegularExpressions;
using NotificationSystem.Application.Common;
using NotificationSystem.Domain.Configuration;

namespace NotificationSystem.Application.Templates;

public sealed record RenderedTemplate(string Title, string Body);

/// <summary>
/// Replaces <c>{Name}</c> tokens with caller-supplied text. It is deliberately not a template language: there are no
/// expressions, and values are inserted literally and never scanned again, so a value such as <c>"{PostTitle}"</c>
/// cannot trigger a second substitution. The output is plain text; clients must encode it for their own medium.
/// </summary>
public static partial class TemplateEngine
{
    public const int MaximumTitleLength = 200;
    public const int MaximumBodyLength = 2000;

    [GeneratedRegex(@"\{([A-Za-z][A-Za-z0-9_]{0,49})\}", RegexOptions.CultureInvariant)]
    private static partial Regex Token();

    public static IReadOnlySet<string> FindPlaceholders(params string[] templates) =>
        templates.SelectMany(template => Token().Matches(template)).Select(match => match.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

    public static IReadOnlyList<string> FindMissing(NotificationTemplate template, IReadOnlyDictionary<string, string> values) =>
    [
        .. template.RequiredPlaceholders
            .Union(FindPlaceholders(template.TitleTemplate, template.BodyTemplate))
            .Where(name => !values.TryGetValue(name, out var value) || string.IsNullOrWhiteSpace(value))
            .Order(StringComparer.Ordinal),
    ];

    public static RenderedTemplate Render(NotificationTemplate template, IReadOnlyDictionary<string, string> values)
    {
        var missing = FindMissing(template, values);
        if (missing.Count > 0)
        {
            throw new RequestValidationException(
                "placeholders", $"The {template.Channel} template requires values for: {string.Join(", ", missing)}.");
        }

        var title = Replace(template.TitleTemplate, values);
        var body = Replace(template.BodyTemplate, values);
        if (title.Length > MaximumTitleLength || body.Length > MaximumBodyLength)
        {
            throw new RequestValidationException(
                "placeholders",
                $"The rendered {template.Channel} text is too long (title {MaximumTitleLength}, body {MaximumBodyLength} characters at most).");
        }

        return new RenderedTemplate(title, body);
    }

    private static string Replace(string template, IReadOnlyDictionary<string, string> values) =>
        Token().Replace(template, match => values[match.Groups[1].Value]);
}
