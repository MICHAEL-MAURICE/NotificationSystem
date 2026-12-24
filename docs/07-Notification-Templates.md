# 7. Notification Templates

**What.** A template holds the title and body for one combination of type, channel and language, with placeholders such as `{SenderName}`.

**Why.** Producers send facts ("Michael", "Distributed Systems"). Wording and translation are changed by an administrator without deploying anything.

## How it works

`CreateNotificationHandler` loads the active templates and, for each requested channel:

1. `TemplateResolver` chooses the language. For `ar-EG` it tries `ar-eg`, then `ar`, then `en`. If none exists, the request is rejected.
2. `TemplateEngine.Render` checks that every placeholder has a value, then replaces them.
3. The result goes into `NotificationContents` with the template id and version.

A missing value is reported by name with status `400`, before anything is saved:

```json
{ "errors": { "placeholders": ["The SignalR template requires values for: PostTitle."] } }
```

Unknown extra placeholders are ignored, because the SignalR and FCM templates of one type may use different ones.

## Versions

An administrator's edit creates version *n + 1* and deactivates version *n*. The unique filtered index `UX_NotificationTemplates_Active` guarantees one active version even when two administrators save at the same time. Old versions stay because `NotificationContents` refers to them.

## Injection

- Values are inserted once and never scanned again. A user named `{PostTitle}` appears as exactly that.
- There are no expressions, loops or file includes.
- The output is **plain text**. A browser must display it with `textContent`, as the demo client does, not with `innerHTML`.
- Lengths are limited to 200 characters for titles and 2,000 for bodies.

## Files

`Domain/Configuration/NotificationTemplate.cs`, `Application/Templates/*`, `Application/Configuration/Templates.cs`, seeds in `Infrastructure/Persistence/DatabaseInitializer.cs`.

## Trade-offs and alternatives

Simple replacement is safe and easy to understand, but cannot express plurals, gender or dates in the reader's format. Arabic has six plural forms, so real localisation would need ICU MessageFormat. Liquid (Fluid, DotLiquid) is an alternative when conditions are needed; Razor is not, because it runs arbitrary code.

## Common failures

| Symptom | Cause |
|---|---|
| `400`, "No active FCM template exists" | A type supports a channel but has no template in the language or in English |
| Old text after an edit | The notification was created before the change. This is intended. |

## At scale

Templates change rarely and are read for every request, so a short in-memory cache is the first optimisation. It is not implemented: the query took 1.6 ms in the recorded trace.
