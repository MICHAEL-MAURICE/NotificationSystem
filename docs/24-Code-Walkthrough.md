# 24. Code Walkthrough

Follow one comment notification through the source. Open the files as you read. Paths start at `src/`; the prefix `NotificationSystem.` is left out.

## 1. The request arrives

`API/Program.cs` builds the application. The middleware order matters: correlation id, exception handler, authentication, authorization.

`API/Controllers/NotificationsController.cs` → `Create` is deliberately thin. It takes the user from the token, the key from the header, and calls the handler. `[Authorize(Policies.CreateNotifications)]` demands the `producer` role.

## 2. Everything is saved at once

`Application/Notifications/CreateNotification.cs` is the most important use case. In order:

1. Validate the request.
2. Look for the idempotency key. Same key and same content returns the first result. Same key, different content is `422`.
3. Load the type and its templates; choose the language; render.
4. Create `NotificationMessage` with contents and recipients (`Domain/Notifications`).
5. For every recipient and channel, create a `NotificationDelivery` and an `OutboxMessage`.
6. Call `SaveChangesAsync` **once**.

Notice that nothing here mentions RabbitMQ, SignalR or Firebase.

**Question to ask yourself:** where would two simultaneous requests with the same key be decided? Not at step 2, which both could pass, but by the unique index at step 6.

## 3. The worker finds it

`Workers.Outbox/OutboxPublisherWorker.cs` loops: dispatch a batch, pause if it was not full.

`Application/Outbox/OutboxDispatcher.cs` → `DispatchBatchAsync` reads like the description of the pattern. It uses interfaces only, so the order of the steps is visible without SQL or AMQP.

`Infrastructure/Persistence/OutboxStore.cs` → `ClaimSql` is the heart of the ranking. Read it from the inside:

- `Buckets`: which scores exist?
- `Candidates`: the oldest N of each score, with their effective score, then the best N overall.
- `UPDATE … OUTPUT`: take the lease and return the rows.

Compare the `CASE` expressions with `Domain/Ranking/RankingPolicy.cs`. They are the same formula.

## 4. It goes to RabbitMQ

`Domain/Ranking/BrokerPriorityMap.cs` turns score 50 into priority 1.

`Infrastructure/Messaging/RabbitMqPublisher.cs` publishes and translates each possible answer into a `PublishOutcome`. `RabbitMqTopology.cs` declares the exchanges and queues.

Back in the dispatcher, `SaveOutcomesAsync` records the result. `WHERE … LockOwner = @WorkerId` in `MarkPublishedAsync` protects against a worker that was too slow.

## 5. A consumer receives it

`Infrastructure/Messaging/RabbitMqDeliveryConsumer.cs` has three layers:

| Method | Responsibility |
|---|---|
| `ExecuteAsync` | Reconnect for ever, with pauses |
| `ConsumeUntilClosedAsync` | One subscription: channel, prefetch, wait for its end, drain |
| `ProcessAsync` | One message: parse, process, **then** acknowledge |

The class knows AMQP but nothing about notifications.

## 6. It is delivered once

`Application/Delivery/DeliveryProcessor.cs` knows notifications but nothing about AMQP. Read `ProcessCoreAsync`, `DeliverAsync`, `SaveResultAsync` in this order.

`Infrastructure/Persistence/InboxStore.cs` decides who may work on the message.

The two `faults.HitAsync` calls mark the places where a crash is interesting. The one between `CallChannelAsync` and `SaveResultAsync` is the window that cannot be closed.

## 7. The two channels

`Realtime/SignalRDeliveryHandler.cs` is short: `Clients.User(userId).ReceiveNotification(...)`, result `Dispatched`.

`Application/Delivery/FcmDeliveryHandler.cs` loads the devices that have not accepted yet, calls the provider and records each answer. `Infrastructure/Push/FirebasePushProvider.cs` builds the Firebase messages and classifies errors.

## 8. The browser

`Realtime/wwwroot/app.js`: connect, then read the inbox, ignore known ids, catch up after reconnecting.

## Extending the system

**A new notification type** needs no code: create it through `/api/admin/notification-types` and add templates.

**A new delivery channel** touches these places, in this order:

1. `NotificationChannel`: a new flag.
2. An `IChannelDeliveryHandler`.
3. `RabbitMqOptions`: its queue. The topology follows from it.
4. `ClaimSql`: the new channel in the `VALUES` list at the top.
5. A worker project.

**A new crash point:** add it to `FaultPoint`, call `HitAsync`, write a test.

## Exercises

1. Remove `READPAST` from `ClaimSql` and run `OutboxTests` and the `publish` load test. What still works, and what gets slower?
2. In `ProcessAsync`, move the acknowledgement before `processor.ProcessAsync`. Which tests fail, and what would users notice?
3. Set `AgingIncrement` to 0 and run scenario H.
4. Set `PrefetchCount` to 200 and compare the `e2e` results for `SecurityAlert`.
