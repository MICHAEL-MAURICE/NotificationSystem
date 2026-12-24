# 9. Notification Ranking

**What.** Every notification type has a *base score* from 0 to 100. While messages wait in the outbox, the ones with the highest *effective score* are published first.

**Why.** Under load a queue forms. First-in, first-out would make a security alert wait behind every "like" that arrived before it.

![Ranking and aging](diagrams/07-ranking-and-aging.svg)

## Default types

| Type | Base score | Broker priority without waiting |
|---|---|---|
| `SecurityAlert` | 100 | 3 |
| `ImportantAnnouncement` | 80 | 2 |
| `MentionCreated` | 60 | 1 |
| `CommentCreated` | 50 | 1 |
| `SystemNotification` | 30 | 0 |
| `LikeReceived` | 20 | 0 |

Scores are data. `PUT /api/admin/notification-types/{id}/ranking` changes one, and notifications created afterwards use it.

## Three numbers

| | Base score | Effective score | Broker priority |
|---|---|---|---|
| Range | 0 to 100 | 0 to 100 | 0 to 3 |
| Set | When the notification is created | Calculated in each claim | When published |
| Changes while waiting | Never | Rises | Never |
| Orders | | The outbox | The RabbitMQ queue |

The formula is in `Domain/Ranking/RankingPolicy.cs`; aging is explained in [10](10-Aging-Mechanism.md). Ties are broken by age, then by id.

## Why ranking has two stages

The outbox can sort by 101 precise scores, but only for messages that have not been published yet. RabbitMQ holds the published ones and offers a few coarse levels. `BrokerPriorityMap` translates:

| Effective score | Priority |
|---|---|
| 81 to 100 | 3 |
| 61 to 80 | 2 |
| 31 to 60 | 1 |
| 0 to 30 | 0 |

RabbitMQ keeps a separate sub-queue per level, and its documentation recommends two to four levels. The bands are configurable under `NotificationRanking:PriorityBands`, and a mapping that does not fit the queue stops the process at startup.

## Backpressure makes ranking work

If the worker moved everything to RabbitMQ at once, the outbox would always be empty and the precise ranking would have nothing to sort. The worker therefore does not publish to a queue that already holds `MaximumQueueDepth` (1,000) ready messages. The rest waits in the outbox, where it is still sorted and still ages. Each channel is checked separately, so a full FCM queue does not hold back SignalR.

A lower limit makes ranking more precise. A higher one keeps consumers busy when the worker pauses.

## What ranking does not do

- It does not interrupt anything. Messages already handed to a consumer are finished first ([11](11-RabbitMQ-Architecture.md) on prefetch).
- It has no visible effect without a backlog. An idle system sends everything at once.
- It does not promise an order between messages handled at the same time.

## Measured effect

A burst of 3,000 notifications of all types, 6,000 deliveries, on one 4-CPU machine ([results/e2e-burst.md](results/e2e-burst.md)):

| Type | SignalR p50 | SignalR p95 | FCM p50 | FCM p95 |
|---|---|---|---|---|
| `SecurityAlert` | 0.9 s | 1.4 s | 1.2 s | 2.1 s |
| `ImportantAnnouncement` | 1.4 s | 2.5 s | 2.2 s | 4.3 s |
| `MentionCreated` | 4.8 s | 8.1 s | 12.3 s | 16.5 s |
| `CommentCreated` | 5.7 s | 8.5 s | 14.2 s | 16.9 s |
| `SystemNotification` | 15.2 s | 21.5 s | 22.2 s | 28.4 s |
| `LikeReceived` | 15.7 s | 21.7 s | 23.7 s | 28.6 s |

The last two are nearly equal because they share broker priority 0.

## Files and tests

`Domain/Ranking/*`, `Application/Ranking/NotificationRankingOptions.cs`, `Infrastructure/Persistence/OutboxStore.cs` (`ClaimSql`). Tests: `RankingTests` (unit), `OutboxTests`, `Scenario_G_a_batch_is_published_in_rank_order`.

## Alternatives

| Approach | Compared with this one |
|---|---|
| One queue per priority with separate consumers | Guarantees each class a share of capacity. More queues to run. The best next step if low priorities need a guaranteed rate. |
| Ranking only in RabbitMQ | Simpler, but coarse, and there is no aging |
| Ranking only in SQL Server, without a broker | Precise, but the database becomes the queue for every consumer |
