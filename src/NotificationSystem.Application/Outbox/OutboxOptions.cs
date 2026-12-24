using System.ComponentModel.DataAnnotations;

namespace NotificationSystem.Application.Outbox;

public sealed class OutboxOptions : IValidatableObject
{
    public const string SectionName = "Outbox";

    [Range(10, 60_000)] public int PollingIntervalMilliseconds { get; set; } = 1000;
    [Range(1, 1000)] public int BatchSize { get; set; } = 100;
    [Range(1, 100)] public int MaximumRetryAttempts { get; set; } = 10;
    [Range(1, 3600)] public int LockDurationSeconds { get; set; } = 30;
    [Range(1, 300)] public int PublisherConfirmationTimeoutSeconds { get; set; } = 10;
    [Range(0.01, 3600)] public double RetryBaseDelaySeconds { get; set; } = 2;
    [Range(0.01, 86_400)] public double RetryMaximumDelaySeconds { get; set; } = 300;

    /// <summary>
    /// Backpressure. A channel is not published to while its queue holds at least this many ready messages, so a
    /// backlog waits in the outbox, where aging still applies. 0 disables the check.
    /// </summary>
    [Range(0, int.MaxValue)] public int MaximumQueueDepth { get; set; } = 1000;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (LockDurationSeconds <= PublisherConfirmationTimeoutSeconds)
        {
            yield return new ValidationResult(
                "LockDurationSeconds must exceed PublisherConfirmationTimeoutSeconds, or a lease can expire while its owner is still waiting.",
                [nameof(LockDurationSeconds)]);
        }
    }
}
