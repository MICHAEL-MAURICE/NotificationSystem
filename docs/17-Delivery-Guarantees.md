# 17. Delivery Guarantees

## In one sentence

An accepted notification is stored durably, is published at least once, and is handed to each channel at least once, or ends in a visible failed state; repeats are filtered except in one small, documented window.

## Step by step

| Step | Guarantee | Mechanism |
|---|---|---|
| Client → API | Exactly one notification per key, if the client sends an `Idempotency-Key` and repeats after an error | Unique index |
| API → database | All or nothing | Transaction |
| Outbox → RabbitMQ | At least once | Claim, confirm, record |
| RabbitMQ → consumer | At least once | Durable queue, acknowledgement after saving |
| Consumer → database | Once | Inbox with fencing |
| Consumer → SignalR | At least once *handed over*, no guarantee of arrival | Inbox as a backup |
| Consumer → FCM | At least once *accepted*, or failed | Retry, dead-letter |
| FCM → phone | Best effort | Outside this system |

These hold while SQL Server and RabbitMQ keep their disks.

## Words that sound alike

| Word | What is known | Where |
|---|---|---|
| Accepted by the API | The request is stored | `202` |
| Published | RabbitMQ has the message on disk | `OutboxStatus.Published` |
| Consumed | A consumer took it from the queue | Log, `ProcessedMessages` |
| Dispatched | SignalR was asked to send it | `DeliveryStatus.Dispatched` |
| Accepted by the provider | Google took it | `DeliveryStatus.ProviderAccepted` |
| Received by the device | Unknown to this system | FCM's own reporting (BigQuery export) |
| Received by a connected client | Unknown to this system | Would need a client acknowledgement |
| Read | The user or client marked it | `NotificationRecipients.IsRead` |

The status names avoid "Delivered", because nobody here can know it.

## Why exactly-once is not possible at the end

The consumer has to do two things: ask Firebase to send, and write down that it did. A crash can happen between them, whichever comes first:

| Order | Crash in between |
|---|---|
| Send, then record | Sent again: a **duplicate** |
| Record, then send | Never sent: a **loss** |

A transaction would need both sides to take part, and Firebase does not. A receiver that ignores repeated ids would solve it, but FCM has no such key. A *timeout* is the same problem without a crash: no answer does not mean not sent.

This project sends first, because a repeated notification is a nuisance and a missing security alert is a problem.

Scenario E produces it with a real process kill:

```text
Fake FCM: 1 of 1 devices accepted delivery e4cc1773-…
Fault injection: killing the process at ConsumerAfterDelivery
Fake FCM: 1 of 1 devices accepted delivery e4cc1773-…
```

## Exactly-once *effects*

What can be achieved is at-least-once delivery plus a receiver that ignores repeats. Inside the system, the inbox table is that receiver. At the edge it is the client: `app.js` keeps known ids, and mobile apps can use `notificationId` in the payload the same way.

## Order

No order is guaranteed. Ranking changes it on purpose, and parallel consumers and retries change it further. Clients should sort by `createdAtUtc`.

## If a message seems lost

| Situation | State | Recovery |
|---|---|---|
| Worker or consumer killed | Leased | Automatic |
| Broker restarted | On disk | Automatic |
| Attempts used up | `Failed` | Replay |
| Broker's disk lost | Outbox `Published`, delivery `Pending` | Not automatic. See the note in [11](11-RabbitMQ-Architecture.md). |
