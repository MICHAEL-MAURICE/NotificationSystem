using System.ComponentModel.DataAnnotations;

namespace NotificationSystem.Infrastructure.Push;

public enum FcmProviderKind
{
    /// <summary>No network access. For development and automated tests.</summary>
    Fake,
    Firebase,
}

public enum FcmTargetKind
{
    /// <summary>The value apps obtain with <c>getToken()</c>. The Admin SDK marks it as deprecated.</summary>
    RegistrationToken,

    /// <summary>A Firebase Installation ID, which the Admin SDK recommends for new apps.</summary>
    InstallationId,
}

public sealed class FcmOptions : IValidatableObject
{
    public const string SectionName = "Fcm";

    public FcmProviderKind Provider { get; set; } = FcmProviderKind.Fake;

    /// <summary>
    /// Path of the service-account file. Leave it empty to use Application Default Credentials, which avoids a key file
    /// entirely on Google Cloud.
    /// </summary>
    public string? CredentialsPath { get; set; }
    public string? ProjectId { get; set; }

    /// <summary>What the registered device tokens are. All apps must use the same kind.</summary>
    public FcmTargetKind TargetKind { get; set; } = FcmTargetKind.RegistrationToken;

    /// <summary>Limit for this process. With several workers, divide the Firebase quota between them.</summary>
    [Range(1, 100_000)] public int MaximumMessagesPerSecond { get; set; } = 500;

    [Range(0, 60_000)] public int FakeLatencyMilliseconds { get; set; } = 20;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Provider == FcmProviderKind.Firebase && !string.IsNullOrWhiteSpace(CredentialsPath) && !File.Exists(CredentialsPath))
        {
            yield return new ValidationResult($"The Firebase credentials file '{CredentialsPath}' does not exist.", [nameof(CredentialsPath)]);
        }
    }
}
