# 21. Failure Scenarios

![Overview](diagrams/11-failure-recovery.svg)

All scenarios can be repeated against the Compose stack. The script needs Bash, `curl`, `jq` and Docker; on Windows use WSL.

```bash
docker compose up --build --detach --wait
```

```bash
scripts/simulate-failure.sh all
```

It takes about three minutes. Single scenarios: `scripts/simulate-failure.sh B E`. The recorded output is in [results/failure-simulation.txt](results/failure-simulation.txt); every check passed. Afterwards, `docker compose up -d` returns to the normal settings.

Crashes are real: with `FaultInjection:CrashAt`, a worker kills its own process at a chosen point, once. Docker restarts it. The leases are shortened to 8 seconds so that recovery is quick to watch; normally it takes up to 30 or 60 seconds.

## A. RabbitMQ is down while requests arrive

**Do:** stop RabbitMQ, send three notifications, start it again.
**Seen:** all three were accepted. Their rows stayed `Pending` with 0 attempts. After the restart all were delivered.
**Why:** the API does not use RabbitMQ. The worker asks the broker before claiming.
**By hand:** `docker compose stop rabbitmq`, then use the demo client.

## B. The outbox worker dies after claiming

**Seen:** the row stayed `Processing` with the dead worker's lease. 8 seconds later the restarted worker logged `Recovered 1 outbox messages from an expired lease`. Two publishing attempts, one call to the provider.
**Why:** a claim is a lease with an end, not a permanent mark.

## C. The outbox worker dies after publishing

**Seen:** the message was in RabbitMQ but not recorded as published. After the lease expired it was published again with the same id. The consumer logged `Duplicate message … ignored (AlreadySucceeded)`. One call to the provider.
**Why:** at-least-once publishing plus an idempotent consumer.

## D. A consumer dies after claiming, before sending

**Seen:** RabbitMQ redelivered within four seconds. The lease was still valid, so the message was postponed: `is being processed elsewhere; checking again in 00:00:05.2`. Then it was taken over. One call to the provider.
**Why:** a busy message is postponed, not acknowledged as a duplicate. Otherwise it would now be lost.

## E. A consumer dies after sending, before saving

**Seen:** **two** calls to the provider for one delivery.
**Why:** nothing recorded the first one. This window cannot be closed ([17](17-Delivery-Guarantees.md)). The check in the script passes when the repeat *happens*, because the purpose is to show the limit. A user's phone usually shows one notification, because both carry the same tag and id.

## F. Firebase is down, SignalR is not

**Do:** the fake provider is switched to `Outage`.
**Seen:** SignalR was `Dispatched` during the outage. FCM was `RetryScheduled` with `UNAVAILABLE` and succeeded after the provider returned.
**Why:** separate queues, consumers and processes.

## G. An important message overtakes a backlog

**Do:** stop the worker, create five notifications from least to most important, start it with a batch size of 1.

```text
created:   LikeReceived LikeReceived CommentCreated MentionCreated SecurityAlert
published: SecurityAlert MentionCreated CommentCreated LikeReceived LikeReceived
```

## H. Aging

**Do:** stop the worker and set the creation times of two "likes" to 100 and 50 minutes ago.
**Seen:** effective scores of 60 and 40 against a new comment's 50, with the base score still 20. The order was old like, comment, younger like.
**Why:** the score is calculated when read. No job updates rows.

## I. How the RabbitMQ queue behaves

```bash
dotnet run -c Release --project tests/NotificationSystem.LoadTests -- priority
```

Strict order in a backlog, prefetched messages go first, and low priorities starve under constant urgent load. Results and interpretation are in [11](11-RabbitMQ-Architecture.md).

## More failures and their effect

| Failure | Effect |
|---|---|
| SQL Server down | The API returns an error and saves nothing. Workers wait and retry. Consumers pause and return messages to the queue. |
| All workers stopped | Messages wait in the outbox, aging continues |
| All consumers stopped | The queue fills to 1,000 messages, then the backlog stays in the outbox |
| One Realtime instance killed (scale-out) | Clients moved to the other in about 2 s, nothing lost |
| Redis down (scale-out) | SignalR deliveries are retried until it returns |
| Unreadable message | Dead-letter queue at once, the next message is processed |
| Message that always crashes its consumer | Abandoned after 5 attempts |

SQL Server down and all consumers stopped follow from the code and the unit and integration tests of their parts; they were not simulated as whole-stack scenarios.
