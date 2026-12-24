using FluentValidation;
using NotificationSystem.Domain.Configuration;

namespace NotificationSystem.Application.Common;

internal static class ValidationExtensions
{
    public static async Task EnsureValidAsync<T>(this IValidator<T> validator, T instance, CancellationToken cancellationToken)
    {
        var result = await validator.ValidateAsync(instance, cancellationToken);
        if (!result.IsValid)
        {
            throw new RequestValidationException(result.Errors
                .GroupBy(error => error.PropertyName)
                .ToDictionary(group => group.Key, group => group.Select(error => error.ErrorMessage).Distinct().ToArray()));
        }
    }

    public static IRuleBuilderOptions<T, string> MustBeChannel<T>(this IRuleBuilder<T, string> rule) =>
        rule.Must(value => ChannelNames.TryParse(value, out _))
            .WithMessage("'{PropertyValue}' is not a supported channel. Use SignalR or FCM.");

    public static IRuleBuilderOptions<T, string> MustBeLanguage<T>(this IRuleBuilder<T, string> rule) =>
        rule.Matches("^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})?$").WithMessage("Use a language code such as 'en' or 'ar-EG'.");
}

public static class ChannelNames
{
    /// <summary>Accepts exactly the two channel names (ignoring case), not numbers or combined flags.</summary>
    public static bool TryParse(string? value, out NotificationChannel channel)
    {
        foreach (var candidate in NotificationChannelExtensions.All)
        {
            if (string.Equals(candidate.ToString(), value, StringComparison.OrdinalIgnoreCase))
            {
                channel = candidate;
                return true;
            }
        }

        channel = NotificationChannel.None;
        return false;
    }

    public static NotificationChannel ParseSet(IEnumerable<string> values) =>
        values.Select(value => TryParse(value, out var channel) ? channel : NotificationChannel.None).ToSet();
}
