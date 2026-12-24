# Final Report

Date: 24 December 2026. All results come from one virtual machine: 4 vCPU Intel Xeon 2.10 GHz, 16 GB RAM, Ubuntu 24.04, Docker 29, .NET SDK 10.0.116.

## 1. Implementation summary

The system is complete for the requested scope: four services, SQL Server, RabbitMQ, SignalR and FCM behind one API, with a demo client, four test projects, a load tool, failure simulations and this documentation. About 9,500 lines of C# without generated migrations. The whole stack starts with `docker compose up --build`.

**One important part is unverified: delivery through the real Firebase service.** It needs a Firebase project, which was not available. Section 14 lists everything that was not executed.

## 2. Final architecture

![Architecture](diagrams/02-high-level-architecture.svg)

The API stores notifications and outbox messages in one transaction. The outbox worker ranks and publishes them with confirmation. RabbitMQ holds one priority queue per channel. The Realtime service and the FCM worker consume idempotently and acknowledge only after the result is stored. → [4](04-System-Architecture.md)

## 3. Solution structure

| Project | Role |
|---|---|
| `Domain`, `Contracts` | Rules and message types, without dependencies |
| `Application` | Use cases and the reliability logic, against interfaces |
| `Infrastructure` | SQL Server, RabbitMQ, Firebase, security, telemetry |
| `API`, `Realtime`, `Workers.Outbox`, `Workers.FCM` | Executables |
| `UnitTests`, `ArchitectureTests`, `IntegrationTests`, `LoadTests` | Verification |

→ [5](05-Clean-Architecture.md)

## 4. Implemented features

All functional requirements are listed with their classes and tests in [2](02-Functional-Requirements.md). In short: creation with idempotency keys, templates, inbox, devices, ranking, aging, retry, dead letters, replay, redelivery, administration, tracing, health checks, retention and fault injection.

## 5. Decisions and trade-offs

The five with the largest consequences:

| Decision | Gained | Paid |
|---|---|---|
| Outbox with polling | No lost messages, ranking in SQL | About 0.5 s added latency on average |
| Send first, then record | No lost deliveries | Rare duplicates |
| Leases instead of locks | Several workers, automatic recovery | Recovery waits up to 30 or 60 s |
| Backlog kept in the outbox | Precise ranking and aging | A depth limit to tune |
| Classic queues on one node | Simple | No replication |

All 17 decisions: [23](23-Architecture-Decisions.md)

## 6. Database design

Twelve tables. Text is rendered once per notification and channel; each recipient and channel has its own delivery and outbox row; each device has its own result. Filtered indexes contain only waiting, leased or unread rows, so their size follows the backlog and not the history. Unique indexes decide races for idempotency keys, consumed messages and active templates. → [6](06-Database-Design.md)

## 7. Ranking and aging

`effective = min(100, base + floor(wait / 5 min) × 2)`, calculated inside the claim query and never stored while waiting. Scores map to four RabbitMQ priorities (0–30, 31–60, 61–80, 81–100). The query reads at most one batch per score group, so its time did not grow between 10,000 and 500,000 waiting rows. → [9](09-Notification-Ranking.md), [10](10-Aging-Mechanism.md)

## 8. Reliability and guarantees

| Between | Guarantee |
|---|---|
| Request and database | All or nothing |
| Outbox and RabbitMQ | At least once |
| RabbitMQ and consumer state | Applied once |
| Consumer and FCM | At least once, or a visible failure |
| Consumer and browser | Best effort, with the inbox as the reliable copy |

Exactly-once delivery to a device is not claimed. Scenario E demonstrates the remaining duplicate. → [17](17-Delivery-Guarantees.md)

## 9. Test results

| Suite | Passed | Failed | Skipped |
|---|---|---|---|
| Unit | 98 | 0 | 0 |
| Architecture | 8 | 0 | 0 |
| Integration (real SQL Server and RabbitMQ) | 58 | 0 | 0 |

The Release build finished without warnings; warnings are treated as errors.

Also checked by script or by hand on the running stack:

| Check | Result |
|---|---|
| Demo client in Chromium | Both tabs of a user received each notification once, another user received none, missed ones were recovered |
| Two Realtime instances with Redis and nginx | 8 clients on both instances received everything; after killing one instance they reconnected in about 2 s without loss or repeats |
| Redis stopped | SignalR deliveries were retried and dispatched after its return |
| Graceful stop during 600 deliveries | Exit code 0 everywhere, all completed, none needed a second attempt |
| Telemetry export | One trace covers all four services |
| Production mode | The API refuses to start with development tokens enabled |
| Logs searched for tokens | None found |

## 10. Failure simulations

Real processes were killed or stopped in the Compose stack. Every check passed. Output: [results/failure-simulation.txt](results/failure-simulation.txt).

| Scenario | Observed |
|---|---|
| A. RabbitMQ down | Requests accepted, no attempts used, delivered after its return |
| B. Worker crash before publishing | Recovered after the lease, one provider call |
| C. Worker crash after publishing | Published twice, one provider call |
| D. Consumer crash before sending | Redelivered, one provider call |
| E. Consumer crash after sending | **Two provider calls. This limit is inherent.** |
| F. Firebase down (fake provider) | SignalR unaffected, FCM delivered later |
| G. Ranking | Published by importance, not by age |
| H. Aging | A 100-minute-old "like" overtook a new comment |
| I. Broker priorities | Strict order; prefetched messages go first; low priorities starved under constant urgent load |

→ [21](21-Failure-Scenarios.md)

## 11. Performance

Everything, including the load generator, shared four CPUs. FCM was the fake provider.

| Measurement | Result |
|---|---|
| Creating notifications, 16 clients | 133 requests/s, p95 188 ms |
| Claiming 100 of 500,000 waiting | p50 11 ms, p95 14 ms (naive query: 132 and 182 ms) |
| Publishing, 1 / 2 / 4 workers | 2,370 / 3,586 / 6,442 messages/s, none twice |
| Burst of 6,000 deliveries | 169 deliveries/s |
| Security alert in the burst, p95 | SignalR 1.4 s, FCM 2.1 s |
| "Like" in the burst, p95 | SignalR 21.7 s, FCM 28.6 s |
| 30 notifications/s, no backlog | p50 0.6–0.9 s, p95 1.1–1.3 s |

These are single runs on a small shared machine and say nothing about large-scale capacity. → [22](22-Performance-and-Scalability.md)

## 12. Running it

```bash
docker compose up --build
```

Then open <http://localhost:5081>. Everything else is in the [README](../README.md).

## 13. Documents and diagrams

**Documents:** [1 Overview](01-System-Overview.md) · [2 Functional](02-Functional-Requirements.md) · [3 Non-functional](03-Non-Functional-Requirements.md) · [4 Architecture](04-System-Architecture.md) · [5 Clean Architecture](05-Clean-Architecture.md) · [6 Database](06-Database-Design.md) · [7 Templates](07-Notification-Templates.md) · [8 Outbox](08-Transactional-Outbox.md) · [9 Ranking](09-Notification-Ranking.md) · [10 Aging](10-Aging-Mechanism.md) · [11 RabbitMQ](11-RabbitMQ-Architecture.md) · [12 Idempotency](12-Idempotent-Consumers.md) · [13 SignalR](13-SignalR-Architecture.md) · [14 Firebase](14-Firebase-Integration.md) · [15 Retry](15-Retry-and-Dead-Letter-Queues.md) · [16 Concurrency](16-Concurrency-and-Locking.md) · [17 Guarantees](17-Delivery-Guarantees.md) · [18 Observability](18-Observability.md) · [19 Docker](19-Docker-and-Deployment.md) · [20 Testing](20-Testing-Guide.md) · [21 Failures](21-Failure-Scenarios.md) · [22 Performance](22-Performance-and-Scalability.md) · [23 Decisions](23-Architecture-Decisions.md) · [24 Code walkthrough](24-Code-Walkthrough.md) · [25 Interview guide](25-Interview-Preparation.md)

**Diagrams** (Mermaid source, SVG and PNG in [diagrams/](diagrams)): [System context](diagrams/01-system-context.svg) · [Architecture](diagrams/02-high-level-architecture.svg) · [Clean Architecture](diagrams/03-clean-architecture.svg) · [Creation](diagrams/04-notification-creation.svg) · [Outbox](diagrams/05-outbox-publishing.svg) · [Consumer](diagrams/06-idempotent-consumer.svg) · [Ranking and aging](diagrams/07-ranking-and-aging.svg) · [RabbitMQ](diagrams/08-rabbitmq-topology.svg) · [Database](diagrams/09-database-erd.svg) · [Deployment](diagrams/10-deployment.svg) · [Failure recovery](diagrams/11-failure-recovery.svg) · [SignalR scaling](diagrams/12-signalr-scaling.svg)

## 14. Limitations and future work

**Not executed or not verified**

- Sending through real Firebase, including `docker-compose.firebase.yml`
- Sign-in with a real identity provider (`Authentication:Authority`)
- RabbitMQ as a cluster, and the application on quorum queues (only their priority behaviour was measured)
- TLS, Kubernetes or any production deployment
- Long-running load tests, Windows and macOS

**Known limits of the design**

- A rare duplicate when a consumer dies between sending and recording
- Under permanent overload, aging turns ranking into first-in, first-out
- Low priorities can starve inside RabbitMQ; the queue depth limit reduces this
- Losing the broker's disk leaves deliveries `Pending` that nobody sends again
- A request for very many recipients is one large transaction

**Deviation from the suggested structure:** `docs/architecture`, `docs/implementation` and `docs/learning-guide` do not exist. The 25 required documents are numbered files in `docs/`, and the learning guide is number 25.

**Next steps**, in suggested order: test with real Firebase; a job for unfinished deliveries; a RabbitMQ cluster; fewer SQL statements per delivery; background fan-out; combining similar notifications. → [22](22-Performance-and-Scalability.md#proposed-not-implemented)
