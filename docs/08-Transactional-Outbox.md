# 8. Transactional Outbox

## The problem: two systems, no common transaction

```csharp
await db.SaveChangesAsync();
await rabbit.PublishAsync(message);   // crash here: saved, but never sent
```

Reversing the lines is no better: the message may be sent for a notification that was then rolled back. A retry loop does not help, because the process that would retry has crashed. A distributed transaction would solve it, but RabbitMQ does not take part in one.

## The pattern

Write the intention to publish into the **same database, in the same transaction**. A separate worker publishes it later.

![Creation](diagrams/04-notification-creation.svg)

`CreateNotificationHandler` calls `SaveChangesAsync` once. Either the notification and its outbox rows both exist, or neither does.

## One outbox message per delivery

A notification to 20 users on two channels creates 40 rows. The alternative, one message that consumers fan out, creates fewer rows but gives every recipient the same priority, retry count and failure. Separate rows let one user's failed push retry alone.

## Publishing

![Publishing](diagrams/05-outbox-publishing.svg)

`OutboxPublisherWorker` calls `OutboxDispatcher.DispatchBatchAsync` in a loop:

1. **Ask the broker.** `GetAcceptingChannelsAsync` returns the channels whose queue has room. If RabbitMQ is down, nothing is claimed and no attempt is used.
2. **Recover.** Rows whose lease has expired become available again.
3. **Claim.** One `UPDATE` picks the best rows, marks them `Processing` and records the owner and a 30-second lease ([9](09-Notification-Ranking.md), [16](16-Concurrency-and-Locking.md)).
4. **Publish.** All messages of the batch are sent, then their confirmations are awaited together, for 10 seconds at most.
5. **Record.** Confirmed rows become `Published`, the others are scheduled again or fail. The `WHERE LockOwner = @WorkerId` condition ignores rows that were lost in the meantime.

No database transaction is open while RabbitMQ is being called.

## States

| Status | Meaning | Next |
|---|---|---|
| `Pending` | Never tried | `Processing` |
| `Processing` | Leased by a worker | `Published`, `RetryScheduled`, `Failed` |
| `RetryScheduled` | Available from `AvailableAtUtc` | `Processing` |
| `Published` | RabbitMQ confirmed | Deleted after 7 days |
| `Failed` | 10 attempts used | Replay by an administrator |

## Publisher confirms

`await channel.BasicPublishAsync(...)` returns only when the broker has confirmed that message, because the channel is created with confirmation tracking. For a persistent message in a durable queue, the confirmation comes after it was written to disk. The client library matches confirmations to messages, so the code keeps no table of sequence numbers.

`mandatory: true` covers a case that confirms alone miss: a message that matches no queue is confirmed *and dropped*. With the flag it is returned and reported as `Unroutable`.

| Result | Counts as an attempt? | Reason |
|---|---|---|
| `Confirmed` | | |
| `BrokerUnavailable` | No | Not the message's fault |
| `TimedOut` | Yes | May or may not be in the queue |
| `Rejected`, `Unroutable` | Yes | A configuration problem that may be permanent |

## What the outbox does not do

It guarantees **at least once**, not exactly once. A worker that dies between step 4 and step 5 leaves rows that are published again. Scenario C shows it, and the idempotent consumer absorbs it.

## Files

`Domain/Messaging/OutboxMessage.cs`, `Application/Outbox/*`, `Infrastructure/Persistence/OutboxStore.cs`, `Infrastructure/Messaging/RabbitMqPublisher.cs`, `Workers.Outbox/OutboxPublisherWorker.cs`.

## Trade-offs

| Advantage | Cost |
|---|---|
| No lost messages, no distributed transaction | Extra writes: one insert and two updates per message |
| The API works while RabbitMQ is down | Added latency of up to one polling interval (1 s) |
| The backlog can be ranked and inspected with SQL | The table needs retention |

**Alternatives:** Change Data Capture (lower latency, no ranking), Service Broker or `NOTIFY`-style signals to replace polling, libraries such as MassTransit or Wolverine that include an outbox. A hand-written one was chosen because learning the mechanism is the goal, and because ranking inside the claim is not something those libraries offer.

## Scale and production

- Several workers run safely side by side. Measured from a prepared backlog: 2,370, 3,586 and 6,442 messages per second with one, two and four publishers, with none published twice ([22](22-Performance-and-Scalability.md)).
- Alert on `outbox.oldest.age`. It reveals a stopped worker, a dead broker and an overload alike.
- `LockDurationSeconds` must exceed `PublisherConfirmationTimeoutSeconds`; startup validation enforces it.
- To reduce latency, lower `PollingIntervalMilliseconds`. An idle poll is a few index seeks.
