# 25. Learning and Interview Guide

Short answers to say aloud, each followed by where to see it in this project. Try to answer before reading.

## Foundations

### Why use asynchronous processing?
The caller needs to know that the notification is *safe*, not that it has *arrived*. Saving takes milliseconds; Firebase may take seconds or be down. Separating the two keeps the API fast and available, and absorbs peaks. **The cost:** the result comes later, so you need status tracking, retries and monitoring.
*See:* `202 Accepted` in `NotificationsController`; scenario A.

### Why RabbitMQ?
It buffers work, distributes it among consumers, redelivers after a crash, isolates the channels from each other and supports priorities. Kafka is better for streams that many readers replay, but has no priorities and no acknowledgement of single messages. For a small system, a database table and one worker can be enough.
*See:* [11](11-RabbitMQ-Architecture.md)

### Why not publish directly after `SaveChanges`?
Because a crash between the two loses the message for ever: the database says it exists, and nobody will ever send it. Publishing first is wrong too, since the transaction may still roll back. This is the **dual-write problem**. Retrying in memory does not help, because the memory is lost as well.
*See:* [8](08-Transactional-Outbox.md)

### How does the Transactional Outbox work?
The message to publish is saved as a row in the same transaction as the business data. A worker reads such rows, publishes them, waits for the broker's confirmation and marks them. The row exists exactly if the business data exists.
*See:* [diagram 4](diagrams/04-notification-creation.svg), [diagram 5](diagrams/05-outbox-publishing.svg)

## Reliability

### Why are idempotent consumers required?
An outbox and a broker both guarantee *at least once*, so repeats are normal. The consumer records message ids under a unique index and ignores the ones it has completed.
**Follow-up: is a unique id enough?** No. If the first consumer crashed after inserting the id, ignoring the repeat loses the message. You need a status and a lease.
*See:* `InboxStore.TryClaimAsync`, [12](12-Idempotent-Consumers.md)

### What happens if the outbox worker crashes?
| When | Result |
|---|---|
| Before claiming | Nothing. Another worker takes the row. |
| After claiming | The lease expires, the row becomes available. |
| After publishing | It is published twice; the consumer drops the second. |

*See:* scenarios B and C

### What happens if a consumer crashes?
RabbitMQ notices the closed connection and redelivers every unacknowledged message. If the crash came before sending, nothing is lost and nothing repeated. If it came between sending and saving, the message is sent again. If it came after saving, the repeat is recognized.
*See:* scenarios D and E

### Publisher confirm or consumer acknowledgement?
They cover the two halves of the journey. A **confirm** goes from the broker to the publisher: "I have it, on disk." An **acknowledgement** goes from the consumer to the broker: "I am finished, delete it." Neither implies the other. A confirm says nothing about processing.
**Trap:** a confirm also arrives for a message that matched no queue. `mandatory` reveals that.

### What does at-least-once mean?
Every message is handled one or more times: never lost, perhaps repeated. *At most once* is the opposite: never repeated, perhaps lost. The difference is only whether you acknowledge after or before the work.

### Why is exactly-once external delivery so hard?
Sending and recording that you sent are two actions in two systems. A crash fits between them, in either order. A timeout is the same problem: no answer does not mean no effect. It needs the *receiver's* help, with an idempotency key. Payment APIs offer one, FCM does not. So aim for at-least-once plus deduplication, which gives exactly-once *effects* where you control the receiver.
*See:* scenario E, [17](17-Delivery-Guarantees.md)

## Ranking and aging

### How do priority queues work?
RabbitMQ keeps a sub-queue per level and serves the highest one that is not empty. This orders messages *waiting in the queue*. It does not interrupt a consumer, and prefetched messages have already left the queue: with a prefetch of 100, an urgent message waited for 100 others in our experiment.
*See:* [results/priority.md](results/priority.md)

### What is notification ranking?
Assigning each type an importance and publishing the most important waiting message first. Here: a score from 0 to 100, sorted precisely in the outbox and mapped to four priorities for RabbitMQ.

### What is starvation?
Low-priority work never runs because more important work keeps arriving. In our experiment 200 low-priority messages received none of 3,000 deliveries.

### How does aging reduce it?
Waiting raises the score, so every message eventually reaches the top. **Say the limit as well:** aging changes the order, not the capacity. Under permanent overload everything reaches the maximum, and the system becomes first-in, first-out.

### Why age before publishing to RabbitMQ?
Because in the outbox the order can still change. After publishing it cannot.

### Can RabbitMQ change the priority of a queued message?
No. You would have to consume it and publish it again, which risks duplicates and races. That is why this system keeps the queue short and the backlog in the outbox.

### Why not update every outbox row periodically?
The score follows from the creation time and the clock, so storing it adds no information. Updating 500,000 rows a minute would lock rows, fill the log, rewrite the index and still be out of date. Calculate it when claiming.
**Follow-up: is calculating it for 500,000 rows not slow?** It would be, so don't. Among equal base scores the oldest is always best, so N rows per score are enough. Measured: 11 ms instead of 132.
*See:* `OutboxStore.ClaimSql`, [6](06-Database-Design.md)

### How can several outbox workers run safely?
`UPDLOCK` reserves rows, `READPAST` skips those reserved by others, and one `UPDATE … OUTPUT` claims them atomically with an owner and an expiry time. Updates later check the owner. In PostgreSQL: `FOR UPDATE SKIP LOCKED`.

## Channels

### SignalR or FCM?
| | SignalR | FCM |
|---|---|---|
| Reaches | Open pages and apps | Devices, even with the app closed |
| Path | Your own connection | Google and Apple |
| Speed | Milliseconds | Usually seconds, not guaranteed |
| You learn | That it was sent | That Google accepted it |
| Offline | Lost, so you need an inbox | Stored for a while |

Most products need both, plus the inbox as the source of truth.

### How does SignalR scale horizontally?
Connections live in one process. A **backplane** (Redis) passes messages to the instance that has the user. **Sticky sessions** keep the two connection requests together. Beyond a few dozen instances, use a managed service or route by user.
**Follow-up: what if an instance dies?** Its clients reconnect elsewhere and fetch what they missed from the inbox.
*See:* [diagram 12](diagrams/12-signalr-scaling.svg)

## Scale

### How would you scale this to millions of users?
Start with numbers: users × notifications per day ÷ 86,400, times a peak factor. One million users with 10 a day is about 115 per second on average. Then find the bottleneck by measuring. Here it was the database and CPU on the consumer side, so: separate machines, more consumers, fewer statements per message. Afterwards background fan-out, date partitions, read replicas, and sharding by user.
Mention **collapsing** ("Michael and 41 others"): the cheapest notification is the one you do not send.

### What would change in a system the size of a large social network?
Be honest that this design would not simply be enlarged. Typically: an event log such as Kafka as the input; fan-out as its own service; storage sharded by user; dedicated connection gateways with a directory of who is connected where; separate capacity per priority class; user preferences and machine-learned relevance; several regions; and aggressive combining and dropping.
What stays: durable acceptance, idempotency, retries with backoff, backpressure, and an inbox as the truth.

## More questions you may get

**What if RabbitMQ loses its disk?** Messages in it are lost while the outbox says `Published`. Use quorum queues on three nodes, and a job that looks for old unfinished deliveries. The job is not implemented here.

**Why a lease and not just a status?** A status set by a crashed process stays for ever. A lease ends.

**What is fencing?** Refusing writes from an owner whose lease has passed to someone else. Without it, a process that was paused could overwrite the newer result.

**Why jitter?** So that messages that failed together do not retry together and overload the provider again.

**Why does readiness not include RabbitMQ in the API?** Because the API works without it. Otherwise a broker outage would take the API out of the load balancer and undo the whole design.

**What would you monitor first?** The age of the oldest waiting message. It rises for almost every kind of trouble.

**How do you test a crash?** At chosen points in the code: in tests with an exception, and in containers by killing the process.

## Drawing it in an interview

1. Draw client → API → database with "notification + outbox, one transaction". Say why.
2. Add worker → RabbitMQ → two queues → two consumers → SignalR and FCM.
3. Ask yourself aloud at each arrow: "what if it crashes here?" Then add confirm, lease, inbox and acknowledgement as the answers.
4. Add ranking and aging in the outbox, and say why not in the broker.
5. Finish with the limits: duplicates at the edge, overload, and what you would measure.

Naming a design's limits before being asked is often what separates a good answer from a very good one.

## Learning path

| Day | Read | Do |
|---|---|---|
| 1 | [1](01-System-Overview.md), [4](04-System-Architecture.md), [24](24-Code-Walkthrough.md) | Run the stack, use the demo client |
| 2 | [8](08-Transactional-Outbox.md), [16](16-Concurrency-and-Locking.md) | Scenarios A to C, read `OutboxTests` |
| 3 | [12](12-Idempotent-Consumers.md), [15](15-Retry-and-Dead-Letter-Queues.md), [17](17-Delivery-Guarantees.md) | Scenarios D to F |
| 4 | [9](09-Notification-Ranking.md), [10](10-Aging-Mechanism.md), [11](11-RabbitMQ-Architecture.md) | Scenarios G to I |
| 5 | [13](13-SignalR-Architecture.md), [14](14-Firebase-Integration.md) | Two browser tabs, disconnect and reconnect |
| 6 | [6](06-Database-Design.md), [18](18-Observability.md), [22](22-Performance-and-Scalability.md) | Load tests, dashboard |
| 7 | [23](23-Architecture-Decisions.md), this guide | Explain the system aloud, exercises in 24 |
