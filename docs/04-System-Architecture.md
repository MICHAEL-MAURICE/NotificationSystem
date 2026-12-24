# 4. System Architecture

![Architecture](diagrams/02-high-level-architecture.svg)

## Processes

| Process | Does | Needs to run | Scales by |
|---|---|---|---|
| Notification API | Accepts requests, serves the inbox, administration | SQL Server | More instances behind a load balancer |
| Outbox publisher worker | Moves outbox messages to RabbitMQ; measures the backlog; deletes old rows | SQL Server, RabbitMQ | More instances |
| Realtime service | Hosts the SignalR hub **and** consumes the SignalR queue | SQL Server, RabbitMQ | More instances plus a backplane |
| FCM worker | Consumes the FCM queue, calls Firebase | SQL Server, RabbitMQ, Firebase | More instances, limited by the Firebase quota |

They are separate processes because they fail and scale for different reasons. A slow Firebase occupies FCM worker threads and nothing else.

They share one database. That makes this **one system with several processes**, not a set of microservices. Separate databases would need the text and status to be exchanged through events, which adds work and no benefit at this size.

## Why the Realtime service consumes its own queue

A SignalR connection is a socket held by one process. `IHubContext<NotificationHub>` in another process compiles and runs, but reaches nobody, because it knows only the connections of its own process. Putting the consumer in the hub's process makes a single instance work with no extra infrastructure. With several instances, Redis links them ([13](13-SignalR-Architecture.md)).

## Data ownership

SQL Server is the source of truth. RabbitMQ holds work in progress and could be emptied without losing the record of what was requested. Redis, when used, stores nothing.

## Communication

| From, to | Style | If the target is down |
|---|---|---|
| Client → API | HTTP | The client retries with the same `Idempotency-Key` |
| API → SQL Server | Transaction | `5xx`, nothing saved |
| Outbox worker → RabbitMQ | Publish with confirmation | Messages wait in the outbox |
| RabbitMQ → consumers | Push with acknowledgement | Messages wait in the queue |
| FCM worker → Firebase | HTTPS | Retry queues |
| Realtime → browser | WebSocket | The inbox API |

## Infrastructure beyond the original list

| Component | Why | Required? |
|---|---|---|
| Redis | SignalR backplane, needed only for two or more Realtime instances | No, `docker-compose.scaleout.yml` |
| nginx | Sticky load balancing for the same case | No, same file |
| Aspire dashboard | Shows logs, traces and metrics in one container | No, `observability` profile |

## Advantages, disadvantages, alternatives

The design accepts requests quickly, isolates failures and can be observed at every step. In return, the result is not known when the request returns, there are more parts to operate, and SQL Server carries both the business data and the queue-like outbox load.

Two alternatives are worth considering. A **single process with a background thread and an outbox** is enough for many applications, and the outbox would still be the right pattern; RabbitMQ becomes useful when channels must scale and fail independently. **Change Data Capture** (for example Debezium) could replace outbox polling. It has lower latency and load, but reads the log in commit order, so ranking and aging would need another place.
