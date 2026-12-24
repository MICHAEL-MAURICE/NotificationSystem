# 16. Concurrency and Locking

## Several outbox workers

Two workers ask for the best 100 messages at the same moment. `OutboxStore.ClaimSql` gives them different rows:

| Hint | Effect |
|---|---|
| `UPDLOCK` | The rows read are reserved for this statement's update |
| `READPAST` | Rows reserved by others are skipped instead of waited for |
| `ROWLOCK` | Locks single rows, not pages |

Selecting, ranking and marking happen in **one `UPDATE` statement**. Two statements would need an open transaction between them.

Without `READPAST`, the second worker would wait for the first and then find the rows taken. Correct, but no faster than one worker. `Concurrent_workers_never_claim_the_same_message` tests it, and the `publish` load test counted 20,000 messages in the queues for 20,000 rows with four publishers.

**Consequence for ranking:** order holds within a batch. With several workers, the second one publishes ranks 101 to 200 at the same time as the first publishes 1 to 100.

## Leases instead of long locks

A database lock ends with its transaction, and keeping a transaction open while calling RabbitMQ or Firebase would hold locks for as long as the network needs. So the claim writes down who owns the row and until when, and commits.

| | Outbox | Inbox |
|---|---|---|
| Owner | `LockOwner` = worker instance | `LockOwner` = random token per claim |
| Duration | 30 s | 60 s |
| Must exceed | Confirmation timeout, 10 s | Provider timeout, 20 s |
| Released after a crash | Next dispatch cycle | When the redelivered or postponed copy arrives |

Startup validation checks both relations.

**Losing a lease.** A stalled worker finds that its update matches no row. The outbox logs it and moves on: the message was or will be published again. The inbox rolls the transaction back ([12](12-Idempotent-Consumers.md)).

**Clocks.** Leases compare times from different machines. Keep clocks synchronised with NTP. An error of a few seconds makes a lease slightly shorter or longer, and duplicates remain harmless. The aging formula treats a creation time in the future as zero waiting time.

## Optimistic concurrency

Entities loaded and changed through EF Core have a `rowversion`. If the row changed in between, saving fails with a `ConflictException`: HTTP `409` in the API, "lease lost" in a consumer.

Read state uses a conditional update (`WHERE IsRead = 0`), so marking twice changes nothing and keeps the first `ReadAtUtc`.

## Unique indexes as judges

Three races are decided by the database, not by a previous check:

| Race | Index |
|---|---|
| Same idempotency key at the same time | `UX_NotificationMessages_IdempotencyKey` |
| Same message on two consumers | `IX_ProcessedMessages_MessageId_ConsumerName` |
| Two active template versions | `UX_NotificationTemplates_Active` |

## Deadlocks and transient errors

EF Core repeats commands after transient SQL errors, including deadlocks. If a commit succeeded but its answer was lost, the repetition hits a primary key that already exists. `CreateNotificationHandler` recognizes its own notification and reports success.

## Shutdown

| Step | Outbox worker | Consumers |
|---|---|---|
| 1 | Stops claiming | Cancels its subscription |
| 2 | Finishes the claimed batch, each step with its own time limit | Finishes running deliveries, up to 25 s |
| 3 | Stops | Closes the channel; unstarted messages return to the queue |

`CancellationToken`s end waiting, not work that is half done. Compose allows 40 s before it kills a container. In a test, all three services were stopped during a run of 600 deliveries. They exited with code 0, all 600 completed after the restart, and none needed a second attempt.

If a process is killed instead, leases expire and the work is recovered.

## Within one process

- Each message has its own dependency injection scope and `DbContext`.
- RabbitMQ channels are shared only for publishing. Creation of connections and channels is guarded by a `SemaphoreSlim`.
- The consumer copies the message body before its first `await`, because the client library reuses the buffer.

## Alternatives

`sp_getapplock` around the claim would allow one worker at a time; it is used for retention, where that is wanted. Leader election has the same limit and more parts. Partitioning messages by hash removes contention, but a dead worker's partition needs reassigning.
