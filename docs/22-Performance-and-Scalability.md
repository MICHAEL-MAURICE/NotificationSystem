# 22. Performance and Scalability

> These numbers describe **one small machine that ran everything at once**: SQL Server, RabbitMQ, all services *and* the load generator on 4 virtual CPUs. They show relations and bottlenecks. They are not a statement about production capacity, and nothing here suggests that the system is ready for the scale of a large social network.

**Environment:** 4 vCPU Intel Xeon 2.10 GHz, 16 GB RAM, virtual machine, Ubuntu 24.04, Docker 29, .NET 10.0.16, SQL Server 2022 CU27 (limited to 3 GB), RabbitMQ 4.3.9. FCM was the fake provider with 20 ms latency. Log level Information. Each run was done once; expect variation of tens of percent.

## Running the tests

Start the stack, then:

```bash
dotnet run -c Release --project tests/NotificationSystem.LoadTests -- api
```

```bash
dotnet run -c Release --project tests/NotificationSystem.LoadTests -- claim
```

```bash
dotnet run -c Release --project tests/NotificationSystem.LoadTests -- publish
```

```bash
dotnet run -c Release --project tests/NotificationSystem.LoadTests -- e2e --notifications 3000 --duplicates 300
```

Without a command it lists all options. `claim` and `publish` use their own temporary database and queues. `api` and `e2e` write to the normal development database. Raw output is in [results/](results).

## Creating notifications

| Clients | Recipients | Requests/s | p50 | p95 | p99 |
|---|---|---|---|---|---|
| 1 | 1 | 37 | 27 ms | 51 ms | 63 ms |
| 4 | 1 | 95 | 42 ms | 70 ms | 86 ms |
| 16 | 1 | 133 | 114 ms | 188 ms | 254 ms |
| 1 | 100 | 2.0 | 447 ms | 1,282 ms | 1,282 ms |

The workers delivered these notifications at the same time and competed for the CPUs. All four were fully used with 16 clients. The SQL statements themselves took about 2 ms on average, and a transaction log write about 4 ms. In a quiet system, one request took 20 ms in the recorded trace.

One request for 100 recipients creates 200 deliveries and is far cheaper than 100 requests.

## Selecting from a large outbox

The claim took 15, 17 and 11 ms (p50) with 10,000, 100,000 and 500,000 waiting rows. The naive query grew from 14 to 132 ms. Table and explanation: [6](06-Database-Design.md).

## Publishing

20,000 waiting messages, batches of 100, without consumers:

| Publishers | Messages/s | Batch p50 | Batch p95 | Published twice |
|---|---|---|---|---|
| 1 | 2,370 | 35 ms | 77 ms | 0 |
| 2 | 3,586 | 51 ms | 96 ms | 0 |
| 4 | 6,442 | 56 ms | 101 ms | 0 |

## Complete deliveries

| Run | Deliveries | Completed/s | Largest backlog | Oldest waiting | Retries | Failures |
|---|---|---|---|---|---|---|
| Burst, 3,000 notifications | 6,000 | 169 | 1,530 | 17 s | 0 | 0 |
| Steady, 30 notifications/s | 1,800 | 59 (all that arrived) | 62 | 1.0 s | 0 | 0 |
| 200 notifications × 20 recipients, 3 devices each | 8,000 | 179 | 5,600 | 31 s | 0 | 0 |
| FCM takes 500 ms, one worker | 800 | 25 | 344 | 1.2 s | 0 | 0 |
| FCM takes 500 ms, three workers | 800 | 57 | 147 | 2.0 s | 0 | 0 |

**Without a backlog** (steady run) every type took 0.6 to 0.9 s at the median and at most 1.4 s at p99. Most of it is waiting for the next poll, 0.5 s on average.

**In the burst** a security alert took 1.2 s through FCM at the median and a "like" 24 s. The full table is in [9](09-Notification-Ranking.md).

**With a slow provider** one worker has 8 slots of 500 ms, so 16 per second is the limit, whatever the CPU does. Three workers finished "likes" in 11 instead of 28 s. Slow providers are answered with concurrency, not with faster code.

**Duplicates:** 300 delivered messages were published again and handled at 492 per second. No additional delivery attempt was made.

**An unavailable provider** is scenario F in [21](21-Failure-Scenarios.md). No load test was made for it.

## Where the time goes

Delivery needs six to seven SQL statements per message (claim, read, mark, read text, read devices, save result, close the inbox row). With everything on four CPUs, the consumers and SQL Server set the limit (about 170 per second), not the publisher (thousands per second). In order of expected benefit:

1. Give SQL Server its own machine with fast log storage.
2. Run more consumer instances.
3. Combine statements: claim and read the delivery in one round trip, save `Processing` together with the claim.
4. Acknowledge and save in batches. This makes a crash repeat more messages.

## Implemented for scale

| | |
|---|---|
| Horizontal workers | Any number of publishers and consumers |
| Horizontal Realtime service | Redis backplane, tested with two instances |
| Batching | Claims, confirmations and status updates by batch |
| Backpressure | `MaximumQueueDepth`, prefetch |
| Provider limits | Token bucket per process, `Retry-After` |
| Retention | Batched deletion |
| Backlog-independent selection | Filtered index and bucket query |

## Proposed, not implemented

| Topic | Proposal |
|---|---|
| **Database partitioning** | Partition outbox, deliveries and attempts by date; remove old data by switching partitions |
| **Archiving** | Copy old notifications to object storage before deletion |
| **Fan-out** | For very many recipients, store the request and create deliveries in chunks in the background, instead of one large transaction |
| **Sharding** | Split inbox and deliveries by user id. The inbox is always read by one user. |
| **Queue partitioning** | Several queues per channel, for example with the consistent hash exchange, so that one queue's single thread is not the limit |
| **Weighted scheduling** | One queue per priority class with its own consumers, for example 6 : 3 : 1. Guarantees every class a share, which neither strict priorities nor aging do. |
| **RabbitMQ high availability** | Three nodes, quorum queues |
| **SignalR** | Azure SignalR Service or routing by user, when Pub/Sub to all instances becomes too much |
| **Rate limiting** | Per producer at the API; a shared limiter for the Firebase quota |
| **Circuit breaker** | Stop calling a provider that is down |
| **Collapsing** | "Michael and 41 others liked your post". Usually the greatest saving of all. |
| **Template cache** | In memory, for a few seconds |

## Millions of users

The number of users matters less than notifications per second at the peak. One million users with 10 notifications a day produce about 115 per second on average, and perhaps ten times that at the peak. Before choosing technology, measure that peak and decide which notifications may be late, combined or dropped.

A likely order of changes: separate machines, more consumers, and fewer statements per message; background fan-out and collapsing; read replicas for the inbox and date partitions; sharding by user, a log such as Kafka for incoming events, and one delivery system per region. Each step should be justified by a measurement of the previous one.
