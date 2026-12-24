# 2. Functional Requirements

Where each requirement is implemented and checked. Test names are in `tests/NotificationSystem.IntegrationTests` unless noted.

| # | Requirement | Implementation | Verified by |
|---|---|---|---|
| F1 | Create a notification for one or many recipients (up to 1,000 per request) on SignalR, FCM or both | `CreateNotificationHandler` | `ApiTests` |
| F2 | Return without waiting for delivery | `202 Accepted` after the commit | `Creating_a_notification_saves_everything_and_returns_before_delivery` |
| F3 | Repeating a request with the same `Idempotency-Key` creates nothing new | Unique index on `(CreatedBy, IdempotencyKey)` plus a request hash | `Concurrent_requests_with_the_same_idempotency_key_create_one_notification` |
| F4 | Templates per type, channel and language, versioned, with required placeholders | `TemplateEngine`, `TemplateResolver`, `Templates.cs` | `TemplateTests` (unit) |
| F5 | Real-time delivery to every open connection of a user | `SignalRDeliveryHandler`, `NotificationHub` | `RealtimeTests` |
| F6 | Push to every active device, each tracked separately | `FcmDeliveryHandler` | `Each_device_is_tracked_separately_and_only_the_failing_one_is_retried` |
| F7 | Inbox: list, filter, count unread, mark one or all as read | `InboxQueryHandler`, `MarkAsRead.cs` | `The_inbox_pages_filters_counts_and_marks_as_read` |
| F8 | Recover notifications missed while offline | `GET /api/notifications?sinceUtc=` | `A_user_who_was_offline_finds_the_notification_in_the_inbox_under_the_same_identifier` |
| F9 | Configurable importance per type | `PUT /api/admin/notification-types/{id}/ranking` | `An_administrator_can_change_ranking_and_templates_for_new_notifications_only` |
| F10 | More important messages are published first | `OutboxStore.ClaimSql` | `Higher_effective_scores_are_claimed_first` |
| F11 | Waiting raises importance, up to a maximum | `RankingPolicy`, `OutboxStore.ClaimSql` | `Aging_lifts_a_waiting_message_above_a_newer_one_without_touching_its_row` |
| F12 | Retry temporary failures with growing delays | `DeliveryProcessor`, `RabbitMqPublisher.PublishRetryAsync` | `A_transient_failure_is_retried_with_a_delay_and_then_succeeds` |
| F13 | Keep and inspect permanently failed messages, and replay them | `FailedMessages`, `ReplayHandler` | `Exhausted_retries_reach_the_dead_letter_queue_and_can_be_replayed_with_the_same_identity` |
| F14 | Deactivate devices whose token is invalid | `FcmDeliveryHandler.Record` | `When_every_token_is_invalid_the_delivery_fails_and_without_devices_it_is_skipped` |
| F15 | Show everything about one notification to an operator | `GET /api/admin/notifications/{id}/deliveries` | `ApiTests`, `scripts/simulate-failure.sh` |

## Endpoints

| Method and path | Role | Purpose |
|---|---|---|
| `POST /api/notifications` | `producer` | Create |
| `GET /api/notifications` | any user | Own inbox. Filters: `isRead`, `sinceUtc`, `cursor`, `pageSize` |
| `GET /api/notifications/{id}` | any user | One of the caller's notifications |
| `GET /api/notifications/unread-count` | any user | Count |
| `PATCH /api/notifications/{id}/read` | any user | Mark as read |
| `PATCH /api/notifications/read-all?upToUtc=` | any user | Mark all as read, leaving newer ones alone |
| `POST`, `GET /api/devices`, `DELETE /api/devices/{id}` | any user | Own devices |
| `GET`, `POST`, `PUT /api/admin/notification-types` | `admin` | Types |
| `PUT /api/admin/notification-types/{id}/ranking` | `admin` | Base score |
| `GET`, `POST`, `PUT /api/admin/templates` | `admin` | Templates. A change creates a new version. |
| `GET /api/admin/notifications/{id}/deliveries` | `admin` | Investigate one notification |
| `GET /api/admin/outbox` | `admin` | Waiting messages with their current effective score |
| `GET /api/admin/failed-messages`, `POST .../{id}/replay` | `admin` | Failed messages |
| `POST /api/admin/notifications/{id}/deliveries/{deliveryId}/redeliver` | `admin` | Send again on purpose |
| `POST /api/dev/token` | none, never in Production | Development tokens |

Swagger UI is at `/swagger` in development.

## Out of scope

Other channels, user preferences and quiet hours, digests, scheduled sending, and an administration interface.
