# 10. Aging Mechanism

## Starvation

Suppose 100 important messages arrive every second and the system can send 100 per second. A "like" that arrived an hour ago has a lower score than every newcomer. It is never sent. This is *starvation*, and every strict priority system has it.

## The solution

Waiting raises the score:

```text
effective = min(100, base + floor(waiting time / 5 minutes) × 2)
```

| Waiting | `LikeReceived` (20) | `CommentCreated` (50) | `SecurityAlert` (100) |
|---|---|---|---|
| 0 min | 20 | 50 | 100 |
| 50 min | 40 | 70 | 100 |
| 100 min | 60 | 90 | 100 |
| 125 min | 70 | 100 | 100 |
| 200 min | 100 | 100 | 100 |

At equal scores the older message wins, so after 200 minutes a "like" comes before every newer message, whatever its type.

```json
"NotificationRanking": {
  "Enabled": true,
  "AgingEnabled": true,
  "AgingIntervalMinutes": 5,
  "AgingIncrement": 2,
  "MaximumRankingScore": 100
}
```

**Choosing values.** Decide the longest acceptable wait *T* for your least important type with base *b*. Then the increment per interval should be about `(100 − b) × interval ÷ T`. For *b* = 20 and *T* = 200 minutes with 5-minute intervals this gives 2.

## Calculated, not stored

No job updates scores. The claim query calculates them from `CreatedAtUtc`, which never changes. `The_SQL_query_and_the_domain_rule_agree` checks the SQL against `RankingPolicy`.

A job that updated every waiting row every minute would write 500,000 rows to say something the clock already says. It would also lock the rows that the workers want, fill the transaction log, move every entry in the claim index, and still be up to a minute out of date.

`GET /api/admin/outbox` shows both scores of waiting messages. Scenario H uses it with controlled timestamps:

```text
LikeReceived,   100 minutes old: base 20, effective 60
LikeReceived,    50 minutes old: base 20, effective 40
CommentCreated,  0 minutes old: base 50, effective 50
published: LikeReceived CommentCreated LikeReceived
```

## Why aging happens before publishing

RabbitMQ fixes a message's priority when it is published. It cannot be changed in the queue. Removing and republishing the message would lose its place, risk duplicates and compete with consumers. So aging has to happen where the message can still be reordered, and a full queue must push the backlog back to that place. `MaximumQueueDepth` does that.

## Limits

- **Aging stops at the broker.** A message with priority 0 can starve inside RabbitMQ if the queue never runs out of higher ones. The experiment in [11](11-RabbitMQ-Architecture.md) shows this happening. The depth limit keeps the affected number small but does not remove the effect.
- **It does not create capacity.** Under *continuous* overload the backlog grows without end. After a while everything waiting has reached 100, and the system is first-in, first-out: urgent messages wait like all others. Aging trades importance for fairness, and only more consumers or fewer messages solve overload.
- **After a long outage** the same happens for a while. Following four hours without RabbitMQ, old "likes" precede new security alerts until the backlog is gone. If that is not acceptable, the formula has to change: cap the *aged* score below the most important types, for example `max(base, min(90, base + bonus))`. Lowering `MaximumRankingScore` does not help, because it caps the whole sum and would pull security alerts down as well.
- **Replays start again.** A replayed message gets a new waiting time. Otherwise a failure from last week would overtake today's alerts.

## Trade-offs and alternatives

Aging is cheap and stateless, but guarantees an *order*, not a *rate*. **Weighted scheduling** over separate queues, for example 6 : 3 : 1, guarantees each class a share of the capacity even under permanent overload. **Deadlines** ("send within 10 minutes", earliest deadline first) express the goal more directly and are a good alternative when product owners can name them.

## Files

`Domain/Ranking/RankingPolicy.cs`, `Infrastructure/Persistence/OutboxStore.cs`, metric `ranking.aging_bonus`.
