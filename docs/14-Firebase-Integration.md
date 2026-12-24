# 14. Firebase Integration

**What.** Firebase Cloud Messaging delivers notifications to Android, iOS (through Apple's service) and browsers, even when the app is closed.

## Two providers, one interface

`IPushNotificationProvider` returns one result per device, already classified.

| | `FakePushProvider` (default) | `FirebasePushProvider` |
|---|---|---|
| Network and credentials | None | Service account or Application Default Credentials |
| Use | Development, tests, simulations | Real devices |

> **Not tested against real Firebase.** The adapter compiles against the Admin SDK 3.7.1, and message building and error classification are unit-tested, but no message has been sent to Google's service, because that needs a Firebase project. Send one to a test device before relying on it.

## Using the fake provider

The device token decides the result:

| Token starts with | Result |
|---|---|
| `fake-invalid` | Invalid token, the device is deactivated |
| `fake-permanent` | Permanent error |
| `fake-transient` | Always a temporary error |
| `fake-flaky` | Fails once, then succeeds |
| anything else | Accepted |

`PUT /dev/fake-fcm/{Normal|Outage|RateLimited}` on the FCM worker changes the behaviour for all devices. These endpoints do not exist in Production or with real Firebase.

## Switching to real Firebase

1. Create a project in the Firebase console and add your app.
2. Under *Project settings → Service accounts*, generate a private key.
3. Save it as `secrets/firebase-service-account.json`. Git and Docker ignore that folder. On Linux, make the file readable for the container's user: `chmod 644` on your own machine only.
4. Set `FIREBASE_PROJECT_ID` in `.env`.
5. Start with the additional file:

```bash
docker compose -f docker-compose.yml -f docker-compose.firebase.yml up --build
```

Without Docker: `Fcm:Provider=Firebase`, `Fcm:CredentialsPath`, `Fcm:ProjectId`. On Google Cloud leave `CredentialsPath` empty and use the workload's identity, which avoids a key file altogether.

6. In the app, obtain the token and register it with `POST /api/devices` after every sign-in and whenever Firebase issues a new one. Remove it at sign-out.

The Admin SDK 3.7 marks registration tokens as deprecated in favour of Firebase Installation IDs. Tokens are still what most apps register, so they are the default. `Fcm:TargetKind=InstallationId` switches.

## Device tokens

A token identifies an app installation, not a person. If another user signs in on the same phone, registering moves the token to them; otherwise they would see the previous user's notifications. Tokens are never logged or returned. A SHA-256 hash provides the unique index.

## Results per device

One FCM delivery covers all active devices of the user. `NotificationDeviceDeliveries` stores each result.

| Firebase says | Class | Effect |
|---|---|---|
| Success | Accepted | Not sent again on a retry |
| `Unregistered`, `SenderIdMismatch` | Invalid token | Device deactivated |
| `InvalidArgument` | Invalid token *or* permanent | Depends on whether the message mentions the token: one bad payload must not deactivate every device |
| `Unavailable`, `Internal`, unknown | Transient | Only this device is retried |
| `QuotaExceeded` | Rate limited | Retried after the time Firebase names |
| `ThirdPartyAuthError` | Permanent | Check the Apple or web push key |

The delivery is `ProviderAccepted` if at least one device accepted, `Failed` if none did, and `Skipped` if the user has no device.

**`ProviderAccepted` means Google took the message.** The phone may be off, or the user may have disabled notifications.

## Repeated sends

FCM has no idempotency key. A crash between Firebase's answer and our database write leads to a second send (scenario E). The Android `tag` and `apns-collapse-id` are set to the notification id, so that a repeat usually replaces the first one on screen. The payload also contains `notificationId`, so that an app can ignore it.

## Rate limiting

`RateLimitedPushProvider` limits each process to `MaximumMessagesPerSecond` with a token bucket. Several workers must share the project's quota: divide it by the number of workers. A shared limiter in Redis would be more exact and is not implemented.

`SendEachAsync` accepts 500 messages per call, but makes one HTTP/2 request for each.

## Alternatives

Azure Notification Hubs and Amazon SNS cover several push services with one API. FCM topics move the fan-out to Google, which suits broadcasts, but gives no result per device and no inbox per user.
