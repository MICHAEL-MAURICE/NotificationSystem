# 12. Idempotent Consumers

## Why duplicates arrive

- The outbox worker crashed after publishing and published again.
- The consumer handled a message, but its acknowledgement was lost.
- The consumer crashed, and RabbitMQ redelivered.
- An operator replayed a message.

RabbitMQ and the outbox both promise *at least once*. The consumer must make a repeat harmless. That is idempotency: doing it twice has the same effect as doing it once.

![Consumer](diagrams/06-idempotent-consumer.svg)

## The inbox table

`ProcessedMessages` has a unique index on `(MessageId, ConsumerName)`. `InboxStore.TryClaimAsync`:

1. Tries to insert a row. Success means nobody has seen the message.
2. Otherwise updates the row *if* it is waiting for a retry or its lease has expired. Success means this consumer took it over.
3. Otherwise reads the row and reports why not.

| Row says | Decision | Reaction |
|---|---|---|
| `Succeeded` | Duplicate | Acknowledge |
| `Failed` | Duplicate | Acknowledge. Only a replay reopens it. |
| `RetryScheduled` | Take over | Deliver |
| `Processing`, lease expired | Take over | Deliver: the owner has crashed |
| `Processing`, lease valid | Busy | Put a copy in a retry queue, look again after the lease |

Steps 1 and 2 are single atomic statements. Two consumers holding the same message cannot both win. "Check whether it exists, then insert" would let both through.

## Why the row alone proves nothing

A tempting shortcut is "a row exists, so it is a duplicate, acknowledge". If the owner crashed after inserting the row, that acknowledgement removes the last copy, and the notification is lost. The status matters, and a busy message is postponed, never acknowledged as finished.

## Leases and fencing

A lease lasts 60 seconds, a provider call at most 20. A consumer may still be paused for longer, by a debugger or a stalled virtual machine. It wakes up believing it owns the message, while another has taken over.

Each claim therefore writes a new random token to `LockOwner`. Saving a result requires `WHERE LockOwner = @token`. The late consumer updates no row, receives a `LeaseLostException`, and its whole transaction is rolled back. This is *fencing*: `An_expired_lease_is_taken_over_by_exactly_one_consumer_and_the_old_owner_is_fenced_off`.

Fencing protects the database. It cannot recall a push that the late consumer already sent.

## The order of the steps

```text
claim → deliver → save delivery status, attempts and inbox result in ONE transaction → acknowledge
```

| Crash after | Result |
|---|---|
| Claim | Redelivered, sent after the lease expires. Correct. (Scenario D) |
| **Deliver** | Redelivered and **sent again**. (Scenario E) |
| Save | Redelivered, recognized, acknowledged. Correct. |

The second line cannot be repaired inside this system. SQL Server and Firebase share no transaction, and FCM accepts no idempotency key. Marking the message as done *before* delivering would exchange a possible repeat for a possible loss. See [17](17-Delivery-Guarantees.md).

## Second line of defence

- FCM: devices that already accepted are stored and skipped on a retry.
- Clients: every message carries `notificationId`. The demo client keeps a map of known ids and ignores repeats.
- Android `tag` and `apns-collapse-id` ask the phone to replace a displayed notification instead of adding one.

## When SQL Server is down

Without the database nothing can be decided safely. The consumer waits (1 to 30 seconds, growing), then returns the message to the queue. Without the pause, the same messages would circle thousands of times per second.

## Files and tests

`Domain/Messaging/ProcessedMessage.cs`, `Infrastructure/Persistence/InboxStore.cs`, `Application/Delivery/DeliveryProcessor.cs`, `Infrastructure/Messaging/RabbitMqDeliveryConsumer.cs`; tests in `ConsumerTests`.

In a load run, 300 already delivered messages were published again: 300 were recognized, with no additional delivery attempt.

## Trade-offs and alternatives

The cost is one insert and one update per message and a table that must be cleaned. Redis with `SET NX` is faster but cannot take part in the transaction that saves the result. RabbitMQ's own message deduplication plugin works only within the broker, and does not know whether processing finished. If the effect itself is a database write, a unique key on the result is simpler than an inbox.
