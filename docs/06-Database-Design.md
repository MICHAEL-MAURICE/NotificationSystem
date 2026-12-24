# 6. Database Design

![Entity relationships](diagrams/09-database-erd.svg)

SQL Server 2022, schema managed by EF Core migrations in `Infrastructure/Persistence/Migrations`. Mapping is in `Persistence/Configurations`.

## Tables

| Table | One row per | Note |
|---|---|---|
| `NotificationTypes` | Type | Base score with a `CHECK` between 0 and 100 |
| `NotificationTemplates` | Template version | Text is never edited; a change adds a version |
| `NotificationMessages` | Notification | Copies the type's base score |
| `NotificationContents` | Notification and channel | Rendered text, stored once for all recipients |
| `NotificationRecipients` | Notification and user | Inbox entry with read state |
| `NotificationDeliveries` | Recipient, channel and sequence | Current state of one delivery |
| `NotificationDeviceDeliveries` | Delivery and device | Which devices accepted, so a retry skips them |
| `NotificationDeliveryAttempts` | Attempt | History only |
| `Devices` | Device token | Unique on a SHA-256 of the token |
| `OutboxMessages` | Message to publish | Its `Id` is the message id in RabbitMQ |
| `ProcessedMessages` | Message and consumer | The idempotency record |
| `FailedMessages` | Permanent failure | Used for inspection and replay |

## Decisions

**Rendered text is stored, not rendered at delivery.** A retry tomorrow must send the text that was requested today, even if the template changed.

**The base score is copied twice**, to the notification and to the outbox row. An administrator's change affects new notifications only, and the claim query needs no join.

**`ProcessedMessages` and `FailedMessages` have no foreign keys.** An idempotency record must outlive the delivery it refers to, and an unreadable message has no delivery at all.

**Overall status is not stored.** `OverallStatusCalculator` derives it when asked. Two channels that finish together would otherwise compete for one row.

**Keys are sequential GUIDs.** Ids are created by the application, which is needed to link rows and to give the message its id before anything is saved. `SequentialGuid` places the timestamp in the last six bytes, because SQL Server compares those first; ordinary UUIDv7 values would look random to its B-tree and split pages.

**Concurrency tokens.** `rowversion` protects types, deliveries and failed messages, which can be changed from two sides. The outbox and inbox use conditional updates (`WHERE LockOwner = @me`) instead, because they are changed in sets.

## Indexes that matter

| Index | Serves |
|---|---|
| `IX_OutboxMessages_Claim (Channel, BaseRankingScore, CreatedAtUtc, Id)`, only waiting rows | The claim query |
| `IX_OutboxMessages_Lease (LockedUntilUtc)`, only claimed rows | Finding expired leases |
| `IX_OutboxMessages_Published (PublishedAtUtc)`, only published rows | Retention |
| `IX_ProcessedMessages_MessageId_ConsumerName`, unique | Decides which consumer wins |
| `IX_NotificationRecipients_Inbox (UserId, CreatedAtUtc DESC, NotificationId DESC)` | Inbox pages by cursor |
| `IX_NotificationRecipients_Unread`, only unread rows | Unread count and filter |
| `UX_NotificationTemplates_Active`, unique, only active rows | At most one active version |

**Filtered indexes** keep the claim index as small as the backlog, whatever the size of the history. With 500,000 waiting rows it measured 28 MB beside a 437 MB table. They have a condition: the query must contain the filter literally. `Status IN (0, 3)` uses the index, `Status = @Status` does not.

## The claim query's plan

The obvious query calculates a score for every waiting row and sorts all of them. Its cost grows with the backlog. The implemented query uses one observation: among rows with the *same base score*, the older one never has a lower effective score. The best N rows must therefore be among the oldest N of each score group.

1. `Buckets` finds the existing (channel, score) groups by jumping through the index, one seek per group.
2. `Candidates` reads at most N rows from the front of each group, in index order.
3. Only those few hundred rows are scored and sorted.

| Waiting messages | Claim p50 | Claim p95 | Naive select p50 | Naive select p95 |
|---|---|---|---|---|
| 10,000 | 14.9 ms | 33.2 ms | 13.7 ms | 21.7 ms |
| 100,000 | 16.6 ms | 42.4 ms | 35.4 ms | 52.5 ms |
| 500,000 | 11.1 ms | 14.2 ms | 132 ms | 182 ms |

The claim stays flat while the naive query grows. The claim's time includes taking the lease, which the naive figure does not. An earlier measurement with `SET STATISTICS IO` at 500,000 rows showed about 1,410 logical reads for a batch of 100. Reproduce the table with the `claim` load test ([22](22-Performance-and-Scalability.md)).

To see the plan yourself, enable "Include Actual Execution Plan" and look for index seeks on `IX_OutboxMessages_Claim` and a sort over a few hundred rows. A scan of the clustered index would mean that the filter no longer matches.

## Isolation

`READ_COMMITTED_SNAPSHOT` is on, so readers of the inbox do not block writers. The claim takes explicit locks and is not affected. Lock escalation is disabled on `OutboxMessages`, because one escalated table lock would block all other publishers and `READPAST` cannot skip a table lock.

## Retention

`RetentionWorker` runs every 15 minutes. `sp_getapplock` lets only one instance do it. Rows are deleted 1,000 at a time so that no delete holds many locks.

| Data | Kept for |
|---|---|
| Published outbox rows | 7 days |
| Idempotency records | 30 days |
| Attempts | 30 days |
| Failed messages | 90 days |
| Notifications and everything below them | 90 days |

Idempotency records must outlive any duplicate that could still arrive. The options validator rejects a value that is not longer than the outbox retention.

At larger scale, deleting becomes expensive. Partition by date and switch out whole partitions, and archive notifications to cheaper storage first if they are needed for audits.

## Migrations

`dotnet run --project src/NotificationSystem.API -- --migrate` applies migrations, adds the default types and templates, and exits. Compose runs it as a one-time `migrator` service. Services do not migrate at startup: several instances would race, and their database accounts should not be allowed to change the schema.

```bash
dotnet tool restore
dotnet ef migrations add <Name> -p src/NotificationSystem.Infrastructure -o Persistence/Migrations
```

For production, generate a reviewed script with `dotnet ef migrations script --idempotent`.
