using System.ComponentModel.DataAnnotations;
using NotificationSystem.Domain.Reliability;

namespace NotificationSystem.Application.Delivery;

public sealed class DeliveryOptions : IValidatableObject
{
    public const string SectionName = "Delivery";

    [Range(1, 100)] public int MaximumAttempts { get; set; } = 5;
    [Range(0.01, 3600)] public double RetryBaseDelaySeconds { get; set; } = 5;
    [Range(0.01, 86_400)] public double RetryMaximumDelaySeconds { get; set; } = 600;

    /// <summary>How long a consumer owns a message. A crashed consumer's message can be retaken after this time.</summary>
    [Range(1, 3600)] public int LeaseSeconds { get; set; } = 60;

    /// <summary>The limit for one provider call. Must be shorter than the lease.</summary>
    [Range(1, 600)] public int ProviderTimeoutSeconds { get; set; } = 20;

    public BackoffPolicy ToBackoffPolicy() => new(
        TimeSpan.FromSeconds(RetryBaseDelaySeconds), TimeSpan.FromSeconds(RetryMaximumDelaySeconds), MaximumAttempts);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (LeaseSeconds <= ProviderTimeoutSeconds)
        {
            yield return new ValidationResult(
                "LeaseSeconds must exceed ProviderTimeoutSeconds, or another consumer can take over a delivery that is still running.",
                [nameof(LeaseSeconds)]);
        }
    }
}
