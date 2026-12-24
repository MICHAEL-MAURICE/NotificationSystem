# 19. Docker and Deployment

![Deployment](diagrams/10-deployment.svg)

```bash
docker compose up --build
```

| Service | Address on your machine |
|---|---|
| Demo client | <http://localhost:5081> |
| API and Swagger | <http://localhost:5080/swagger> |
| RabbitMQ management | <http://localhost:15672> (`notifications` / `local-dev-password`) |
| SQL Server | `localhost,1433` (`sa` / `Local_Dev_Passw0rd`) |

All ports are bound to `127.0.0.1`. Copy `.env.example` to `.env` to change passwords and ports. The defaults in the files are for local use only and are public by nature.

## Files

| File | Purpose |
|---|---|
| `docker/Dockerfile` | One build for all services, one final target each |
| `docker-compose.yml` | The complete stack |
| `docker-compose.firebase.yml` | Adds real Firebase ([14](14-Firebase-Integration.md)) |
| `docker-compose.scaleout.yml` | Two instances of each worker, Redis, nginx ([13](13-SignalR-Architecture.md)) |
| `docker-compose.simulation.yml` | Fault injection, used by the script |

## Start order

1. SQL Server and RabbitMQ start and become healthy.
2. `migrator` applies the migrations and default data, then exits with code 0.
3. The services start.

`depends_on` applies only to the first start. If SQL Server or RabbitMQ disappears later, every service reconnects by itself.

SQL Server's image runs only on x64. On Apple Silicon, Docker Desktop emulates it.

## Images

- The project files are copied and restored before the source, so a code change does not download packages again.
- The final images have the ASP.NET runtime only and run as an unprivileged user.
- The runtime image has no `curl`. `docker/healthcheck.sh` makes the HTTP request with Bash.
- RabbitMQ, SQL Server, Redis and nginx versions are pinned. This matters most for RabbitMQ, whose priority behaviour differs between versions.

## Configuration

Every option can be set through an environment variable, with `__` between the levels: `Outbox__BatchSize=50`. Options are validated at startup, so a wrong value stops the process with a message instead of causing strange behaviour later.

| Section | Important options (defaults) |
|---|---|
| `Outbox` | `PollingIntervalMilliseconds` 1000, `BatchSize` 100, `LockDurationSeconds` 30, `MaximumRetryAttempts` 10, `MaximumQueueDepth` 1000 |
| `NotificationRanking` | `AgingIntervalMinutes` 5, `AgingIncrement` 2, `PriorityBands` |
| `RabbitMq` | `PrefetchCount` 16, `ConsumerConcurrency` 8, `MaximumPriority` 3, `RetryTiersSeconds` |
| `Delivery` | `MaximumAttempts` 5, `LeaseSeconds` 60, `ProviderTimeoutSeconds` 20 |
| `Fcm` | `Provider` Fake, `MaximumMessagesPerSecond` 500 |
| `Authentication` | `Authority`, or `SigningKey` |
| `Retention` | Days per table |

## Stopping

`docker compose stop` lets running work finish. `docker compose down` removes the containers and keeps the data. `docker compose down -v` **deletes the data** as well.

## Towards production

This Compose file is a development environment. For real use:

| Topic | Change |
|---|---|
| Environment | `ASPNETCORE_ENVIRONMENT=Production` disables development tokens, Swagger, the demo and fault injection |
| Identity | `Authentication:Authority` instead of a shared key |
| Secrets | From a secret store, never from `.env` |
| SQL Server | Managed or an availability group, TLS with a real certificate, no `sa` |
| RabbitMQ | Three nodes, quorum queues (read the priority trap in [11](11-RabbitMQ-Architecture.md)), TLS |
| Orchestration | Kubernetes: `/health/live` and `/health/ready` as probes, `terminationGracePeriodSeconds: 40`, the migrator as a Job |
| Autoscaling | FCM workers by queue depth, outbox workers by `outbox.oldest.age` |
| Realtime | WebSockets and session affinity at the ingress |

**Updates without downtime.** Old and new versions run side by side for a while. Add database columns first and remove them one release later. Consumers should understand a new message schema before publishers send it; `SchemaVersion` exists for this.
