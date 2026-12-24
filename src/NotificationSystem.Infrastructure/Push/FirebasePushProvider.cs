using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Google.Apis.Auth.OAuth2;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NotificationSystem.Application.Delivery;

namespace NotificationSystem.Infrastructure.Push;

/// <summary>Sends through Firebase Cloud Messaging with the Admin SDK.</summary>
/// <remarks>
/// FCM has no idempotency key: sending the same message twice shows it twice. The Android tag and the APNs collapse
/// identifier only ask the device to replace a notification that is still displayed, which hides most repeats.
/// </remarks>
public sealed class FirebasePushProvider : IPushNotificationProvider, IDisposable
{
    public const int MaximumBatchSize = 500; // limit of SendEachAsync

    private readonly FirebaseApp _app;
    private readonly FirebaseMessaging _messaging;
    private readonly ILogger<FirebasePushProvider> _logger;
    private readonly FcmTargetKind _targetKind;

    public FirebasePushProvider(IOptions<FcmOptions> options, ILogger<FirebasePushProvider> logger)
    {
        _logger = logger;
        var settings = options.Value;
        _targetKind = settings.TargetKind;
        var credential = string.IsNullOrWhiteSpace(settings.CredentialsPath)
            ? GoogleCredential.GetApplicationDefault()
            : CredentialFactory.FromFile<ServiceAccountCredential>(settings.CredentialsPath).ToGoogleCredential();
        _app = FirebaseApp.Create(new AppOptions { Credential = credential, ProjectId = settings.ProjectId }, "notification-system");
        _messaging = FirebaseMessaging.GetMessaging(_app);
    }

    public async Task<IReadOnlyList<PushResult>> SendAsync(
        PushContent content, IReadOnlyList<PushTarget> targets, CancellationToken cancellationToken)
    {
        var results = new List<PushResult>(targets.Count);
        foreach (var chunk in targets.Chunk(MaximumBatchSize))
        {
            try
            {
                var response = await _messaging.SendEachAsync(chunk.Select(target => CreateMessage(content, target, _targetKind)), cancellationToken);
                results.AddRange(chunk.Zip(response.Responses, (target, reply) => reply.IsSuccess
                    ? new PushResult(target.DeviceId, PushOutcome.Accepted, reply.MessageId)
                    : ToResult(target.DeviceId, reply.Exception)));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The whole call failed, for example because the credentials were refused. Retrying is safe here.
                _logger.LogError(exception, "The Firebase call for delivery {DeliveryId} failed", content.DeliveryId);
                results.AddRange(chunk.Select(target => new PushResult(
                    target.DeviceId, PushOutcome.Transient, ErrorCode: "FIREBASE_CALL_FAILED", Error: exception.GetType().Name)));
            }
        }

        return results;
    }

    internal static Message CreateMessage(PushContent content, PushTarget target, FcmTargetKind targetKind)
    {
        var id = content.NotificationId.ToString();
        var message = new Message
        {
            Notification = new FirebaseAdmin.Messaging.Notification { Title = content.Title, Body = content.Body },
            Data = new Dictionary<string, string>
            {
                ["notificationId"] = id, // lets the app ignore a repeat
                ["deliveryId"] = content.DeliveryId.ToString(),
                ["type"] = content.Type,
            },
            Android = new AndroidConfig { Priority = Priority.High, Notification = new AndroidNotification { Tag = id } },
            Apns = new ApnsConfig
            {
                Headers = new Dictionary<string, string> { ["apns-collapse-id"] = id },
                Aps = new Aps { Sound = "default" },
            },
        };

        if (targetKind == FcmTargetKind.InstallationId)
        {
            message.Fid = target.Token;
        }
        else
        {
#pragma warning disable CS0618 // Deprecated by the SDK in favour of installation ids, but still what most apps register.
            message.Token = target.Token;
#pragma warning restore CS0618
        }

        return message;
    }

    private static PushResult ToResult(Guid deviceId, FirebaseMessagingException exception) => new(
        deviceId, Classify(exception.MessagingErrorCode, exception.Message), ErrorCode: exception.MessagingErrorCode?.ToString() ?? exception.ErrorCode.ToString(),
        Error: exception.Message, RetryAfter: exception.HttpResponse?.Headers.RetryAfter?.Delta);

    internal static PushOutcome Classify(MessagingErrorCode? code, string message) => code switch
    {
        MessagingErrorCode.Unregistered or MessagingErrorCode.SenderIdMismatch => PushOutcome.InvalidToken,

        // Also used for a malformed payload, and one bad payload must not deactivate every device.
        MessagingErrorCode.InvalidArgument => message.Contains("registration token", StringComparison.OrdinalIgnoreCase)
            ? PushOutcome.InvalidToken
            : PushOutcome.Permanent,
        MessagingErrorCode.QuotaExceeded => PushOutcome.RateLimited,
        MessagingErrorCode.ThirdPartyAuthError => PushOutcome.Permanent,
        _ => PushOutcome.Transient,
    };

    public void Dispose() => _app.Delete();
}
