# 18. Observability

Three kinds of signals, all through OpenTelemetry: **logs** say what happened, **traces** show one notification's path, **metrics** show the state of the whole system.

## See it

```bash
OTEL_EXPORTER_OTLP_ENDPOINT=http://dashboard:18889 docker compose --profile observability up --build
```

Open <http://localhost:18888>. The Aspire dashboard keeps data in memory only. In production, point the same variable at a collector. Without it, logs still go to the console.

## One trace through four services

![A trace](images/trace.png)

The API request took 20 ms. The gap after it is the wait for the next outbox poll. Then both channels were published and handled in parallel.

A trace normally ends when the request returns. Here the API stores the W3C `traceparent` in the outbox row, the publisher continues it and passes it on in a message header, and the consumer continues it again. A retry days later still belongs to the original trace.

Polling an empty outbox every second would produce a useless trace each time. `RootSampler` drops traces that begin with a database call. `Telemetry:TraceSampleRatio` samples the rest.

## Correlation id

Each request has an `X-Correlation-Id`, either supplied by the caller or generated. It is returned in the response, stored with the notification and the outbox row, sent as the AMQP correlation id, and appears in every log line about that notification. Supplied values are limited to letters, digits, `-` and `_`, so that nobody can inject lines into the log.

## Investigating one notification

A user says: "I did not get the alert."

1. **Ask the API.** `GET /api/admin/notifications/{id}/deliveries` shows each delivery, its outbox state, the priority used, every device and every attempt with its error.
2. **Read the state:**

| Outbox | Delivery | Meaning | Look at |
|---|---|---|---|
| `Pending` | `Pending` | Not published yet | Outbox worker, RabbitMQ, `outbox.oldest.age` |
| `Processing` for more than 30 s | `Pending` | The worker crashed | Released automatically |
| `Published` | `Pending` | Waiting in the queue | Queue depth, consumers |
| `Published` | `RetryScheduled` | Temporary failure | The last attempt's error |
| `Published` | `Dispatched` | Given to SignalR | Was the user connected? Is it in the inbox? |
| `Published` | `ProviderAccepted` | Google has it | The device: token, permissions, power saving |
| `Published` | `Skipped` | No active device | Was the device registered? Why deactivated? |
| any | `Failed` | Gave up | `/api/admin/failed-messages`, then replay |

3. **Search the logs** for the correlation id to see the story across services:

```bash
docker compose logs | grep 606c8c5b573f4e029956a29b66bbfecc
```

4. **Open the trace** if the question is where the time went.

## Metrics

| Metric | Use |
|---|---|
| `outbox.oldest.age` | **The most important alert.** Rises if anything before RabbitMQ is stuck. |
| `outbox.backlog` | Load compared with capacity |
| `rabbitmq.queue.depth` | Per queue, including retry and dead-letter queues |
| `notifications.created` | Incoming load by type |
| `outbox.published`, `outbox.publish_failures` | Publishing |
| `outbox.claim.duration` | The claim query |
| `outbox.wait.duration` | Time in the outbox, by priority |
| `outbox.leases_recovered` | Greater than zero: a worker crashed or stalled |
| `ranking.aging_bonus` | High values: the system cannot keep up |
| `deliveries.processed` | By channel and outcome |
| `deliveries.duplicates` | Some are normal, many are not |
| `deliveries.processing.duration`, `deliveries.end_to_end.duration` | Speed, by channel and priority |

Names and labels are in `Application/Diagnostics/NotificationDiagnostics.cs`. Labels never contain user or notification ids, because each new value creates a new time series.

**Suggested alerts:** oldest age above 60 s for 5 minutes; any growth of a dead-letter queue; end-to-end p95 for priority 3 above your target; a consumer that is not ready.

## Health endpoints

| Path | Checks | Use |
|---|---|---|
| `/health/live` | Only that the process answers | Restart decision |
| `/health/ready` | SQL Server; RabbitMQ and the subscription where they are used | Traffic decision, monitoring |

Liveness has no dependencies on purpose. Restarting every service because the database is down would make the recovery slower. The API's readiness does not include RabbitMQ, because the API works without it.

## What is not logged

Message text, placeholder values, device tokens, JWTs and credentials. After all simulations and load tests, a search of the service logs for JWTs, test device tokens and `access_token` values found nothing. User ids are not in log messages either; log lines use notification and delivery ids.

## Trade-offs

Information logs for every message are helpful here and expensive at high volume. Lower the level through configuration (`Serilog__MinimumLevel__Default=Warning`) and rely on metrics and sampled traces.
