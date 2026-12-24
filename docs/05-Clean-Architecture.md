# 5. Clean Architecture

![Dependencies](diagrams/03-clean-architecture.svg)

**Rule:** source code dependencies point inwards. The ranking formula does not know that SQL Server exists; SQL Server code knows the ranking formula.

| Project | Contains | References |
|---|---|---|
| `Domain` | Entities with private setters, state rules, `RankingPolicy`, `BrokerPriorityMap`, `BackoffPolicy` | Nothing |
| `Contracts` | The RabbitMQ message, the hub contract, API request and response types | Nothing |
| `Application` | Use cases, `OutboxDispatcher`, `DeliveryProcessor`, interfaces for the outside world | Domain, Contracts, EF Core (abstractions) |
| `Infrastructure` | EF Core model and SQL, RabbitMQ, Firebase, JWT, telemetry | Application |
| `API`, `Realtime`, `Workers.*` | `Program.cs`, controllers, hub | Infrastructure |

`tests/NotificationSystem.ArchitectureTests/LayerTests.cs` checks these rules on every test run, including that hosts do not reference each other and that entities have no public setters.

## Ports and adapters in this code

| Interface (Application) | Implementation |
|---|---|
| `INotificationDbContext` | `NotificationDbContext` |
| `IOutboxStore` | `OutboxStore` |
| `IInboxStore` | `InboxStore` |
| `IMessagePublisher` | `RabbitMqPublisher` |
| `IPushNotificationProvider` | `FirebasePushProvider`, `FakePushProvider`, wrapped by `RateLimitedPushProvider` |
| `IChannelDeliveryHandler` | `FcmDeliveryHandler` (Application), `SignalRDeliveryHandler` (Realtime) |
| `IFaultInjector` | `NoFaultInjector`, `CrashFaultInjector` |

`SignalRDeliveryHandler` lives in the Realtime project because it needs the hub's own process.

## CQRS, applied lightly

Commands and queries are separate types with separate handlers (`ICommandHandler`, `IQueryHandler` in `Abstractions/Handlers.cs`). Queries project directly into response types without loading entities. There is no second read database and no mediator library: controllers receive the handler they need by injection, so "go to definition" leads straight to the code.

## Deliberate compromises

- **Application uses EF Core's `DbSet`.** Hiding it behind repositories would add a layer that only forwards calls. The SQL Server provider and raw SQL stay in Infrastructure.
- **The claim query repeats the ranking formula in SQL.** Sorting must happen in the database. The integration test `The_SQL_query_and_the_domain_rule_agree` compares both versions over many values.
- **`Contracts` has both message and API types.** They could be split when another team needs only one of them.

## Trade-offs

Rules can be tested in milliseconds (98 unit tests run in under a second) and Firebase can be replaced by a fake. The cost is more projects and interfaces. For a small CRUD application a single project is the better choice.
