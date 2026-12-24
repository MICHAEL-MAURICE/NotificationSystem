# 3. Non-Functional Requirements

| Quality | Goal | How it is met | Evidence |
|---|---|---|---|
| Reliability | No accepted notification is lost when one process crashes or the broker is down | Outbox, publisher confirms, durable queues and messages, acknowledgement after persistence | Scenarios A to F ([21](21-Failure-Scenarios.md)) |
| Consistency | A notification and its outbox messages exist together or not at all | One SQL Server transaction | `If_the_outbox_insert_fails_nothing_is_saved` |
| Duplicate safety | Repeated messages do not repeat the effect, except in one documented window | Inbox table with leases and fencing | Scenarios C, D and E |
| Fairness | Low-ranked messages are eventually published | Aging, with stated limits | [10](10-Aging-Mechanism.md) |
| Availability of acceptance | The API needs only SQL Server | It never contacts RabbitMQ or Firebase | Scenario A |
| Isolation | A Firebase outage does not delay SignalR | Separate queues, consumers and processes | Scenario F |
| Scalability | Workers can be added without coordination | `READPAST` claims, competing consumers | [22](22-Performance-and-Scalability.md) |
| Observability | One notification can be followed across all services | Correlation id, W3C trace context stored in the outbox row | [18](18-Observability.md) |
| Security | Users reach only their own data | Identity comes from the token's `sub` claim | `Users_cannot_reach_each_others_data` |
| Maintainability | Business rules can be tested without infrastructure | Clean Architecture, enforced by tests | [5](05-Clean-Architecture.md) |

## Security decisions

- The user is always the token's `sub` claim. No endpoint reads a user id of the caller from the URL, query or body. Another user's notification returns `404`, so its existence is not revealed either.
- SignalR sends the token in the query string because browsers cannot set headers on a WebSocket. `AuthenticationExtensions` accepts that only on the hub path, and nginx does not log query strings.
- Device tokens are never returned by the API, logged, or placed in RabbitMQ messages. `TokenHash` allows a unique index without comparing the token itself.
- Messages in RabbitMQ carry identifiers and the recipient id, not the text.
- Swagger, development tokens, fault injection, the fake FCM controls and the demo client are not available when the environment is Production. The process refuses to start if development tokens are enabled there.
- Credentials are read from configuration. `.env` and the contents of `secrets/` are ignored by Git and by Docker.

**Before real use**, set `Authentication:Authority` to an identity provider, use TLS everywhere, encrypt device tokens at rest, use separate database accounts with minimal rights instead of `sa`, and add rate limiting per producer.

## What is not promised

- Exactly-once delivery to a user's device. Nobody can promise that; see [17](17-Delivery-Guarantees.md).
- Survival of a lost SQL Server or RabbitMQ disk. The Compose setup runs one node of each.
- A specific throughput. Document 22 reports what one small machine did.
