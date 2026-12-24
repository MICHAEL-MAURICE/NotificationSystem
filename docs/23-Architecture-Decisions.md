# 23. Architecture Decisions

Each entry: the decision, why, what it costs, and when to decide differently.

### 1. Transactional outbox instead of publishing directly
Saving and publishing cannot be made atomic otherwise. **Cost:** polling delay and extra writes. **Reconsider** when losing a notification is acceptable. → [8](08-Transactional-Outbox.md)

### 2. One outbox message per recipient and channel
Each delivery has its own priority, retries and result. **Cost:** a request for 1,000 recipients on two channels inserts 2,000 outbox rows in one transaction. **Reconsider** for very large audiences: background fan-out or FCM topics.

### 3. Ranking in the outbox *and* in RabbitMQ
The outbox ranks precisely and lets messages age. RabbitMQ orders what has already left. **Cost:** two mechanisms, linked by a depth limit. **Reconsider** when each class needs a guaranteed rate: one queue per class. → [9](09-Notification-Ranking.md)

### 4. Effective score calculated when reading
The clock already contains the information; a background job would write every waiting row repeatedly. **Cost:** the formula exists in C# and in SQL. A test compares them. → [10](10-Aging-Mechanism.md)

### 5. Leases instead of open transactions
No lock is held during network calls. **Cost:** recovery waits for the lease to expire, and late owners must be fenced off. → [16](16-Concurrency-and-Locking.md)

### 6. Send first, then record
A crash causes a repeat instead of a loss. **Cost:** rare duplicate notifications. **Reconsider** where a repeat is worse than a loss. → [17](17-Delivery-Guarantees.md)

### 7. Inbox table in SQL Server, not in Redis
The idempotency record and the delivery result are saved in one transaction. **Cost:** more load on SQL Server. → [12](12-Idempotent-Consumers.md)

### 8. Retry queues instead of `requeue`
The delay is held by the broker and no consumer is blocked. **Cost:** four extra queues per channel. → [15](15-Retry-and-Dead-Letter-Queues.md)

### 9. Failed messages in a table *and* in a dead-letter queue
The table can be searched and replayed. The queue is visible to broker tools. **Cost:** two places; the table is the authority.

### 10. The SignalR consumer runs in the hub's process
Only that process holds the connections. **Cost:** consumers and connections scale together. → [13](13-SignalR-Architecture.md)

### 11. Classic priority queues
Simple and sufficient for one broker node. **Reconsider** for a cluster: quorum queues on 4.3 or later, with priorities 1 to 4. → [11](11-RabbitMQ-Architecture.md)

### 12. RabbitMQ.Client directly, without a framework
Confirms, prefetch and recovery are what this project teaches. **Cost:** about 700 lines that a framework would provide. **Reconsider** in a product team, where MassTransit, Wolverine or NServiceBus save maintenance.

### 13. Handlers without a mediator library
Two interfaces are enough for direct injection. **Cost:** no pipeline for cross-cutting behaviour; validation is called explicitly.

### 14. EF Core plus hand-written SQL for the queue operations
EF Core cannot express `UPDLOCK, READPAST` or `UPDATE … OUTPUT`. **Cost:** SQL Server only. PostgreSQL would use `FOR UPDATE SKIP LOCKED`.

### 15. A fake Firebase as the default
Everyone can run and break the system without an account. **Cost:** the real adapter is less tested. This is stated openly in [14](14-Firebase-Integration.md).

### 16. A custom load tool instead of k6 or NBomber
The interesting questions concern claims, publishers and priorities, which HTTP tools do not reach. **Cost:** simpler statistics; it runs on the machine it measures.

### 17. .NET 10 and pinned versions
.NET 10 is a long-term support release. `Directory.Packages.props` fixes all package versions in one file. `Microsoft.Bcl.Cryptography` is pinned only because an older indirect version has a published security advisory (GHSA-jhxf-6qff-p2jg).
