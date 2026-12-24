# Notification System

A distributed notification system in .NET 10, built to be **read, run and broken on purpose**. A producer calls one API; users receive the notification in the browser through **SignalR** and on their devices through **Firebase Cloud Messaging (FCM)**. Important notifications go first, waiting ones gain importance, and no accepted notification is lost when a process crashes.

![Architecture](docs/diagrams/02-high-level-architecture.svg)

## Quick start

You need Docker with Compose v2 and about 6 GB of free memory.

```bash
docker compose up --build
```

Open the demo client at <http://localhost:5081>, sign in with any name, and send yourself a notification. No Firebase account is needed: a fake provider takes its place.

| | |
|---|---|
| Demo client | <http://localhost:5081> |
| Swagger UI | <http://localhost:5080/swagger> |
| RabbitMQ | <http://localhost:15672> (`notifications` / `local-dev-password`) |

![Demo client](docs/images/demo-client.png)

## Goals and scope

The project teaches how a reliable asynchronous system is built: why each pattern exists, how it is implemented, and where it stops helping. The code is production-oriented, but it has not run in production, and [some parts are untested](#limitations). SignalR and FCM are the only channels.

## Features

- Create notifications for up to 1,000 recipients per request, with an idempotency key
- Versioned templates in several languages, per type and channel
- Transactional outbox with publisher confirms and crash recovery
- Ranking by importance, with aging against starvation
- Several outbox workers and consumers side by side, without double claims
- Idempotent consumers with leases and fencing
- Retries with growing delays, dead-letter queues, replay and redelivery
- Inbox with unread count, read state and catch-up after a disconnection
- Tracking per user, channel, device and attempt
- One trace and one correlation id from the request to the delivery
- Fault injection that kills real processes at chosen points

## Technology

| Area | Used |
|---|---|
| Runtime | .NET 10 LTS, C# 14, ASP.NET Core, SignalR |
| Data | SQL Server 2022, EF Core 10.0.16 |
| Messaging | RabbitMQ 4.3.9, RabbitMQ.Client 7.3.1 |
| Push | FirebaseAdmin 3.7.1 |
| Observability | Serilog, OpenTelemetry 1.22.0 |
| Tests | xUnit v3, Testcontainers, NetArchTest |
| Optional | Redis 7.4 and nginx for scale-out, Aspire dashboard for telemetry |

All package versions are in `Directory.Packages.props`. Reasons for these choices: [Architecture Decisions](docs/23-Architecture-Decisions.md).

## How a notification travels

1. **API.** Renders the text, saves the notification and its outbox messages in one transaction, answers `202`.
2. **Outbox worker.** Claims the messages with the highest effective score, publishes them, waits for RabbitMQ's confirmation, marks them as published.
3. **RabbitMQ.** One priority queue per channel.
4. **Realtime service / FCM worker.** Records that it is working on the message, delivers, saves the result, acknowledges.
5. **Client.** Shows it once, using its id. Whatever was missed is in the inbox.

## Solution structure

```text
src/
  NotificationSystem.Domain           Rules: ranking, states, backoff. No dependencies.
  NotificationSystem.Contracts        Messages and API types
  NotificationSystem.Application      Use cases, outbox dispatcher, delivery processor
  NotificationSystem.Infrastructure   SQL Server, RabbitMQ, Firebase, telemetry
  NotificationSystem.API              REST API; also applies migrations
  NotificationSystem.Realtime         SignalR hub, SignalR consumer, demo client
  NotificationSystem.Workers.Outbox   Outbox publisher, retention
  NotificationSystem.Workers.FCM      FCM consumer
tests/                                Unit, architecture, integration and load tests
docs/                                 Documents, diagrams, results
docker/                               Dockerfile, health check, nginx configuration
scripts/simulate-failure.sh           Failure scenarios
```

## Local development

You need the .NET 10 SDK and Docker. Start only the infrastructure in containers:

```bash
docker compose up -d sqlserver rabbitmq
```

Create the database (again after each new migration):

```bash
dotnet run --project src/NotificationSystem.API -- --migrate
```

Then run each service in its own terminal, or start all four from your IDE:

```bash
dotnet run --project src/NotificationSystem.API
```

```bash
dotnet run --project src/NotificationSystem.Realtime
```

```bash
dotnet run --project src/NotificationSystem.Workers.Outbox
```

```bash
dotnet run --project src/NotificationSystem.Workers.FCM
```

`appsettings.Development.json` contains matching local settings.

## Docker

| Task | Command |
|---|---|
| Start in the background and wait | `docker compose up --build --detach --wait` |
| Logs of one service | `docker compose logs -f outbox-worker` |
| Two instances of everything, with Redis and nginx | `docker compose -f docker-compose.yml -f docker-compose.scaleout.yml up --build` |
| Stop, keep data | `docker compose down` |
| Stop and **delete all data** | `docker compose down -v` |

To change passwords or ports, copy `.env.example` to `.env`. SQL Server keeps its first password inside its data volume, so changing it later requires deleting the volume. Details: [Docker and Deployment](docs/19-Docker-and-Deployment.md).

### Database migrations

Compose applies them with the one-time `migrator` service. To add one:

```bash
dotnet tool restore
```

```bash
dotnet ef migrations add <Name> -p src/NotificationSystem.Infrastructure -o Persistence/Migrations
```

### RabbitMQ

The services declare exchanges and queues themselves. Settings are in the `RabbitMq` section, for example `RabbitMq__PrefetchCount=16`. Topology and priority behaviour: [RabbitMQ Architecture](docs/11-RabbitMQ-Architecture.md).

### Real Firebase

Save the service account as `secrets/firebase-service-account.json` (ignored by Git), set `FIREBASE_PROJECT_ID` in `.env`, and run:

```bash
docker compose -f docker-compose.yml -f docker-compose.firebase.yml up --build
```

Steps and restrictions: [Firebase Integration](docs/14-Firebase-Integration.md).

## API examples

Get a development token (the endpoint does not exist in Production):

```bash
TOKEN=$(curl -s localhost:5080/api/dev/token -H 'Content-Type: application/json' \
  -d '{"userId":"admin","roles":["producer","admin"]}' | jq -r .accessToken)
```

Create a notification:

```bash
curl -s localhost:5080/api/notifications \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' -H 'Idempotency-Key: comment-42' \
  -d '{
    "notificationType": "CommentCreated",
    "recipientIds": ["ada"],
    "channels": ["SignalR", "FCM"],
    "language": "en",
    "placeholders": { "SenderName": "Michael", "PostTitle": "Distributed Systems" }
  }'
```

```json
{"notificationId":"…","status":"Pending","duplicate":false}
```

Send the same request again: the id is the same and `duplicate` is `true`.

Read the recipient's inbox:

```bash
ADA=$(curl -s localhost:5080/api/dev/token -H 'Content-Type: application/json' -d '{"userId":"ada"}' | jq -r .accessToken)
curl -s "localhost:5080/api/notifications?isRead=false" -H "Authorization: Bearer $ADA"
```

See what happened to a notification, step by step:

```bash
curl -s localhost:5080/api/admin/notifications/<id>/deliveries -H "Authorization: Bearer $TOKEN" | jq
```

Here FCM shows `Skipped`, because `ada` has no device yet. Register one and send another notification with a new key:

```bash
curl -s localhost:5080/api/devices -H "Authorization: Bearer $ADA" -H 'Content-Type: application/json' \
  -d '{"deviceToken":"fake-phone-of-ada","platform":"Android"}'
```

All endpoints: [Functional Requirements](docs/02-Functional-Requirements.md#endpoints).

## Trying SignalR

Open <http://localhost:5081> in two tabs with the same name, and a third with another name. A notification reaches both tabs of the user and not the third. Then press **Disconnect**, send from the other tab, and reconnect: the missed notification is fetched from the inbox.

For your own client, connect to `/hubs/notifications` with `accessTokenFactory` and listen for `ReceiveNotification`. `src/NotificationSystem.Realtime/wwwroot/app.js` is a complete example.

## Ranking and aging

```text
effective score = min(100, base score + floor(waiting time / 5 minutes) × 2)
```

| Message | Base | Waited | Effective | Sent |
|---|---|---|---|---|
| `SecurityAlert` | 100 | 0 min | 100 | 1st |
| `LikeReceived` | 20 | 100 min | 60 | 2nd |
| `CommentCreated` | 50 | 0 min | 50 | 3rd |
| `LikeReceived` | 20 | 50 min | 40 | 4th |

The score is calculated when a worker claims messages. No row is updated while waiting. See [Ranking](docs/09-Notification-Ranking.md) and [Aging](docs/10-Aging-Mechanism.md).

## Tests

```bash
dotnet test tests/NotificationSystem.UnitTests
```

```bash
dotnet test tests/NotificationSystem.ArchitectureTests
```

The integration tests start their own SQL Server and RabbitMQ in Docker:

```bash
dotnet test tests/NotificationSystem.IntegrationTests
```

## Failure simulations

With the stack running (needs Bash, `curl` and `jq`; on Windows, WSL):

```bash
scripts/simulate-failure.sh all
```

Eight scenarios, about three minutes: broker down, crashes at four points, Firebase down, ranking and aging. Then `docker compose up -d` restores the normal settings. Explanations: [Failure Scenarios](docs/21-Failure-Scenarios.md).

## Load tests

```bash
dotnet run -c Release --project tests/NotificationSystem.LoadTests -- e2e --notifications 1000
```

Other commands: `api`, `claim`, `publish`, `priority`. On one virtual machine with 4 CPUs that ran everything including the load generator, a burst completed about 170 deliveries per second. Security alerts took 1.4 s (SignalR) and 2.1 s (FCM) at p95, "likes" 22 s and 29 s. This says how the system behaves, not what it could do on real servers: [Performance and Scalability](docs/22-Performance-and-Scalability.md).

## Documentation

| Topic | Documents |
|---|---|
| **Start here** | [Overview](docs/01-System-Overview.md) · [Code walkthrough](docs/24-Code-Walkthrough.md) · [**Learning and interview guide**](docs/25-Interview-Preparation.md) · [Final report](docs/FINAL-REPORT.md) |
| Requirements | [Functional](docs/02-Functional-Requirements.md) · [Non-functional](docs/03-Non-Functional-Requirements.md) |
| Architecture | [System](docs/04-System-Architecture.md) · [Clean Architecture](docs/05-Clean-Architecture.md) · [Database](docs/06-Database-Design.md) · [Decisions](docs/23-Architecture-Decisions.md) |
| Core patterns | [Outbox](docs/08-Transactional-Outbox.md) · [Ranking](docs/09-Notification-Ranking.md) · [Aging](docs/10-Aging-Mechanism.md) · [Idempotent consumers](docs/12-Idempotent-Consumers.md) · [Retry and dead letters](docs/15-Retry-and-Dead-Letter-Queues.md) · [Concurrency](docs/16-Concurrency-and-Locking.md) · [Guarantees](docs/17-Delivery-Guarantees.md) |
| Components | [Templates](docs/07-Notification-Templates.md) · [RabbitMQ](docs/11-RabbitMQ-Architecture.md) · [SignalR](docs/13-SignalR-Architecture.md) · [Firebase](docs/14-Firebase-Integration.md) |
| Operation | [Observability](docs/18-Observability.md) · [Docker](docs/19-Docker-and-Deployment.md) · [Testing](docs/20-Testing-Guide.md) · [Failures](docs/21-Failure-Scenarios.md) · [Performance](docs/22-Performance-and-Scalability.md) |
| Diagrams | [Twelve diagrams](docs/diagrams) as Mermaid source, SVG and PNG |

## Limitations

- **Real Firebase has never been used with this code.** The adapter compiles and its logic is unit-tested, but nothing has been sent to Google.
- A crash between sending and recording repeats a notification. No system can prevent this with FCM.
- Aging does not help against permanent overload, and it stops once a message is in RabbitMQ.
- The Compose setup has one SQL Server and one RabbitMQ node. If the broker's disk is lost, messages in it are not sent again automatically.
- Sign-in against a real identity provider is prepared but untested.
- "Dispatched" and "ProviderAccepted" do not mean that a person saw the notification.

## Future improvements

Suggested order: test with a real Firebase project; add a job that finds published but unfinished deliveries; move to a RabbitMQ cluster with quorum queues; reduce SQL statements per delivery; create large fan-outs in the background; combine similar notifications; user preferences and quiet hours; a circuit breaker for Firebase. Details are in [Performance and Scalability](docs/22-Performance-and-Scalability.md#proposed-not-implemented).
