# 11. RabbitMQ Architecture

![Topology](diagrams/08-rabbitmq-topology.svg)

## Why a broker

It holds work while consumers are busy or down, distributes it among instances, redelivers it after a crash, and lets the channels run independently. The API does not need it to accept requests.

## Topology

Every process declares the whole topology when it connects (`RabbitMqTopology`). Declaring is idempotent, so the start order does not matter.

| Object | Name | Properties |
|---|---|---|
| Main exchange | `notifications.exchange` | direct, durable |
| Main queues | `notifications.signalr.queue`, `notifications.fcm.queue` | classic, durable, `x-max-priority: 3`, dead-letters to `notifications.dlx` |
| Retry exchange | `notifications.retry.exchange` | direct, durable |
| Retry queues | `notifications.<channel>.retry.<5, 30, 120, 600>s.queue` | TTL, dead-letters back to the main exchange |
| Dead-letter exchange | `notifications.dlx` | direct, durable |
| Dead-letter queues | `notifications.<channel>.dlq` | kept 14 days |

One queue per channel isolates failures: a Firebase outage fills only the FCM queue.

Queue arguments are fixed at creation. Changing one produces `PRECONDITION_FAILED` until the queue is deleted or renamed.

## The message

Identifiers and ranking data only, as JSON with a schema version (`Contracts/Messaging/NotificationDeliveryMessage.cs`). The consumer reads the text from SQL Server. The message stays small, and personal text is not copied into broker files and management screens.

## Priority: what really happens

`dotnet run -c Release --project tests/NotificationSystem.LoadTests -- priority` observes the broker alone. Results with RabbitMQ 4.3.9 ([results/priority.md](results/priority.md)):

**A backlog is delivered strictly by priority.** With 800 mixed messages waiting, positions 1 to 200 were priority 3, 201 to 400 priority 2, and so on. Within one priority the order was first in, first out.

**Prefetch limits the effect.** An urgent message arrives while the consumer works on a low-priority backlog:

| Prefetch | Messages handled before the urgent one |
|---|---|
| 1 | 1 |
| 16 | 16 |
| 100 | 100 |

Priority orders the *queue*. A message that has been handed to a consumer is out of its reach, and nothing interrupts it.

**Low priorities can starve in the queue.** With urgent messages arriving as fast as they were handled, 200 waiting low-priority messages received *none* of 3,000 deliveries, on classic and on quorum queues, with prefetch 1 and 16.

> The RabbitMQ 4.3 documentation says that classic queues prevent starvation by cycling through the priorities. This experiment did not show such cycling. Do not depend on it without testing your own version and load. The protection in this system is aging in the outbox and a short queue.

## Prefetch and concurrency

`PrefetchCount` (16) is the number of unacknowledged messages one consumer may hold. `ConsumerConcurrency` (8) is how many it handles at once.

- Prefetch equal to concurrency gives the best ranking, but a slot stays empty for a network round trip after each message.
- About twice the concurrency keeps the slots busy. This is the default here.
- A large prefetch hides the backlog in one consumer's memory, where neither priority nor other instances can reach it.

A consumer that has free slots receives any message at once, urgent or not. More consumers means less waiting and therefore less need for priority.

## Classic or quorum queues

| | Classic (used here) | Quorum |
|---|---|---|
| Copies | One node | Raft majority of 3 or 5 nodes |
| Node lost | Queue unavailable until it returns; a lost disk loses messages | Continues |
| Priorities | `x-max-priority`, strict in the experiment | Strict with 32 levels **since 4.3**; two levels with a 2 : 1 ratio before |
| Message without priority | 0 | 4 |
| Delivery limit | None | Built in, 20 by default |
| Cost | Low | More disk and network traffic |

Classic queues are used because the project runs one broker node, where replication has no effect. A production cluster should use quorum queues on RabbitMQ 4.3 or later.

**A trap when switching:** RabbitMQ.Client omits a priority of 0 (`IsPriorityPresent() => Priority != default`), and a quorum queue treats a missing priority as 4. Messages of priority 0 would overtake 1, 2 and 3. The first run of the experiment showed exactly that. Before switching, move the bands to 1 to 4. `PriorityScenario.cs` does this for its quorum test.

Losing the broker's disk loses the messages in it, although SQL Server still shows the rows as `Published`. Those deliveries stay `Pending`. Finding deliveries that were published long ago and never completed, and publishing them again, is not implemented; it is the first addition to make before running a non-replicated broker in production.

## Connections

Each process has one connection (`RabbitMqConnection`), the consumer has its own channel, and the publisher has one with confirmations. The client's automatic recovery is **off**. It restores connections, but not channels closed by a channel error, and it hides the moment when unacknowledged deliveries become invalid. Instead, the publisher opens a new channel when it needs one, and `RabbitMqDeliveryConsumer` runs a loop that reconnects with growing pauses of up to 30 seconds. One mechanism covers both cases, and it is tested in scenario A.

## Alternatives

| | Why not here |
|---|---|
| Kafka | Excellent for streams and replay. No priorities, no per-message acknowledgement. |
| Azure Service Bus, Amazon SQS | Good managed choices. Neither offers message priority; both would need several queues. |
| Redis Streams | Light, but durability depends on configuration, and it has no priorities. |
| SQL Server only | Realistic for small systems. |

MassTransit and similar libraries would hide the mechanisms this project wants to show, and recent MassTransit versions need a commercial licence.

## Production

Three nodes with quorum queues, TLS, one user per service with limited rights, and alerts for disk and memory alarms. During such an alarm RabbitMQ blocks publishers; here this appears as confirmation timeouts, and the outbox keeps the messages.
