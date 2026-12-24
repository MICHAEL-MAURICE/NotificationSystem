# 15. Retry and Dead-Letter Queues

## Two retry loops

| | Publishing (outbox → RabbitMQ) | Delivery (RabbitMQ → provider) |
|---|---|---|
| Where the message waits | Outbox row with `AvailableAtUtc` | Retry queue |
| Attempts | 10 | 5 |
| Delay | 2 s doubling to 300 s | 5 s doubling to 600 s |
| Counter | `OutboxMessages.AttemptCount` | `ProcessedMessages.AttemptCount` |
| Afterwards | `Failed`, `FailedMessages` | `Failed`, `FailedMessages`, dead-letter queue |

The counters are in the database. An `x-attempt` header is added for people reading the queue, but nothing depends on it, because a redelivered message carries an old value.

## Which errors are retried

| Class | Example | Reaction |
|---|---|---|
| Transient | Timeout, `Unavailable`, unexpected exception | Retry |
| Rate limited | `QuotaExceeded` | Retry, no sooner than the provider asks |
| Permanent | All tokens invalid, credentials for Apple missing | Fail at once |
| Invalid contract | Unreadable JSON, unknown schema version | Dead-letter at once |
| Our own infrastructure | SQL Server unreachable | Pause, return to the queue, no attempt used |

## Backoff with jitter

`BackoffPolicy`: `delay = min(maximum, base × 2^(attempt − 1))`, half of it fixed and half random. Doubling gives a troubled provider room. The random half prevents a thousand messages that failed together from returning together.

## How delayed retry works in RabbitMQ

RabbitMQ has no "deliver later". The usual technique is a queue without consumers whose messages expire into another queue:

```text
FCM queue → consumer fails → retry queue (waits) → expires → main exchange → FCM queue
```

**Several tiers are needed.** A queue removes expired messages only at its head. In a single queue, a message that waits 600 s would hold back one behind it that waits 5 s. Tiers of 5, 30, 120 and 600 seconds limit that effect: `PublishRetryAsync` uses the shortest tier that covers the delay and sets the exact time on the message.

The consumer publishes the copy, **waits for its confirmation**, and then acknowledges the original. A crash between the two leaves two copies, which the inbox handles. The other order could lose the message.

The retried message keeps its id and its priority.

`BasicNack(requeue: true)` alone would put the message back at once and create a tight loop.

## Dead letters

A permanently failed delivery is saved in `FailedMessages` with its payload, error and attempt count, in the same transaction that marks it `Failed`. The consumer then rejects the message, and RabbitMQ moves it to `notifications.<channel>.dlq`.

The **table** is the record for people and tools: it can be searched and is backed up. The **queue** makes failures visible in RabbitMQ and in the depth metric, and is limited to 14 days.

A message that crashes its consumer every time never reaches the error handling. The claim counts attempts *before* delivery, so it is abandoned after the fifth crash (`A_message_that_always_crashes_its_consumer_is_eventually_abandoned`).

## Replay and redelivery

| | Replay | Redeliver |
|---|---|---|
| Endpoint | `POST /api/admin/failed-messages/{id}/replay` | `POST /api/admin/notifications/{id}/deliveries/{deliveryId}/redeliver` |
| Purpose | Finish what failed | Send again, although it succeeded |
| Message and delivery id | Same | New, `Sequence + 1` |
| Devices that accepted | Skipped | Sent again |

A replay goes back through the outbox, so there is one publishing path. Its waiting time starts again. If retention has removed the outbox row, it is rebuilt from the saved payload under the same id. Each failed message can be replayed once; a second failure creates a new entry.

Fix the cause first. Replaying a thousand messages into a broken provider produces a thousand new failures.

## Alternatives

The *delayed message exchange* plugin gives exact delays, but keeps messages on one node without replication. RabbitMQ 4.3 quorum queues offer their own delayed retry for returned messages, which is worth examining when moving to them. Scheduling retries in the database is precise and easy to inspect, but brings polling back.

An in-process retry (Polly) suits delays of milliseconds. It is not used here, because it would hold a consumer slot and a lease while waiting. A **circuit breaker** around Firebase would save pointless calls in a long outage; it is a sensible addition and not implemented.

## Files

`Domain/Reliability/BackoffPolicy.cs`, `Application/Delivery/DeliveryProcessor.cs`, `Application/Operations/ReplayAndRedeliver.cs`, `Infrastructure/Messaging/RabbitMqTopology.cs`, `RabbitMqPublisher.cs`.
