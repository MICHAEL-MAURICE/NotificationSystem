# 20. Testing Guide

| Project | Tests | Time here | Needs |
|---|---|---|---|
| `UnitTests` | 98 | under 1 s | Nothing |
| `ArchitectureTests` | 8 | about 1 s | Nothing |
| `IntegrationTests` | 58 | about 45 s | Docker |
| `LoadTests` | A console tool | about 1 min per command | The running stack |

```bash
dotnet test tests/NotificationSystem.UnitTests
```

```bash
dotnet test tests/NotificationSystem.IntegrationTests
```

The integration tests start their own SQL Server and RabbitMQ containers with Testcontainers. They do not use the Compose stack.

## Unit tests

They cover rules without infrastructure: the ranking formula and its limits, priority bands, backoff, template rendering, language fallback, state transitions, overall status, claim decisions, Firebase error classification. Time and randomness are passed in, so no test waits.

## Integration tests

The behaviour that matters here lives in SQL Server's locks and RabbitMQ's queues. A mock would only confirm our own assumptions, and EF Core's in-memory provider has neither locks nor filtered indexes. So these tests use the real servers.

`TestSystem` gives each test its own database and its own RabbitMQ virtual host. Tests can run in parallel, and one that breaks connections does not disturb another. Several hosts can be built in one test to imitate several instances.

| Question | Test class |
|---|---|
| Is everything saved together? Who may do what? | `ApiTests` |
| Ranking, aging, concurrent claims, leases | `OutboxTests` |
| Confirms, priorities, unroutable messages, reconnecting | `PublishingTests` |
| Duplicates, fencing, retry, dead letters, replay, devices | `ConsumerTests` |
| Hub authorization, several connections, offline recovery | `RealtimeTests` |
| What the broker does with priorities | `QueuePriorityTests` |

## How crashes are tested

In-process tests throw a `SimulatedCrash` at one of four points through `IFaultInjector`. This checks the state left behind, quickly and precisely.

That is not a real crash, because `finally` blocks still run. `scripts/simulate-failure.sh` therefore kills real processes in containers at the same points ([21](21-Failure-Scenarios.md)).

## Rules the tests follow

- Names say what the system does, so a failure is readable without opening the code.
- Waiting uses `Eventually(condition)` with a time limit, not a fixed sleep.
- Aging is tested by changing `CreatedAtUtc`, not by waiting for hours.

## Checked by hand or by script, not by the test suite

The demo client in a real browser, the scale-out setup, telemetry export, graceful shutdown during load. The results are in the documents of the respective topics. **Real Firebase has not been tested.**

## Useful additions

Browser tests for the demo client in the suite, contract tests between publisher and consumer when they are released separately, and long soak tests for memory and connection leaks.
