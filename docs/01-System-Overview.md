# 1. System Overview

The system accepts a request such as "tell user 123 that Michael commented" and delivers it in two ways: through **SignalR** to browsers that are open right now, and through **Firebase Cloud Messaging (FCM)** to phones and other devices. Every notification is also stored, so a user who was offline finds it in the inbox later.

![System context](diagrams/01-system-context.svg)

## The problem

Sending a notification looks like one line of code. It becomes difficult when these things are true at once:

- The caller must not wait for Firebase, and must not fail because RabbitMQ is down.
- An accepted notification must not be lost, whichever process crashes, at whatever moment.
- Messages are sometimes delivered twice by the infrastructure, but users should not normally see them twice.
- A security alert must not wait behind ten thousand "likes", and the likes must still arrive eventually.

Each point has a well-known pattern. The project shows how the patterns fit together, and where each one stops helping.

| Requirement | Pattern | Document |
|---|---|---|
| Fast, independent acceptance | Asynchronous processing | [4](04-System-Architecture.md) |
| No lost messages | Transactional Outbox | [8](08-Transactional-Outbox.md) |
| Repeats without repeated effects | Idempotent Consumer | [12](12-Idempotent-Consumers.md) |
| Urgent first | Ranking and priority queues | [9](09-Notification-Ranking.md), [11](11-RabbitMQ-Architecture.md) |
| Nothing waits forever | Aging | [10](10-Aging-Mechanism.md) |
| Temporary failures | Retry with backoff, dead-letter queues | [15](15-Retry-and-Dead-Letter-Queues.md) |

## One notification from start to finish

1. A business service calls `POST /api/notifications` with a type, recipients, channels and placeholder values.
2. The API picks the templates, renders the text and saves everything in one transaction, including one *outbox message* per recipient and channel. It answers `202 Accepted`.
3. The outbox worker claims waiting messages, highest effective score first, and publishes them to RabbitMQ. It records them as published only after RabbitMQ confirms.
4. The Realtime service takes messages from the SignalR queue and pushes them to the user's open connections. The FCM worker takes messages from the FCM queue and calls Firebase once per device.
5. Each consumer first records that it is working on the message, then delivers, then stores the result, and only then acknowledges.

On an idle development machine this took 0.89 s in a recorded trace, most of it waiting for the next outbox poll ([18](18-Observability.md)).

## Vocabulary

| Term | Meaning |
|---|---|
| Notification | One event with its text. May have many recipients. |
| Recipient | One user's inbox entry, with its read state. |
| Delivery | One recipient on one channel. The unit that is published, retried and tracked. |
| Outbox message | The database row that says "this delivery must be published". Its id is the message id everywhere. |
| Base score | Importance from 0 to 100, set per notification type. |
| Effective score | Base score plus a bonus for waiting time. Calculated, never stored while waiting. |
| Broker priority | RabbitMQ's level, 0 to 3, derived from the effective score at publishing. |

## Where to start

Run the system with the [README](../README.md), then read documents 8, 9 and 12. They contain the core ideas. Document [24](24-Code-Walkthrough.md) follows one request through the source files.
