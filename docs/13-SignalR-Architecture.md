# 13. SignalR Architecture

**What.** SignalR keeps a connection open (WebSocket, or Server-Sent Events and long polling as fallbacks) through which the server sends messages to a browser.

**Why.** Without it, the browser would have to ask for news every few seconds.

## Implementation

| Part | File |
|---|---|
| Hub, requires a valid token, has no callable methods | `Realtime/NotificationHub.cs` |
| Maps connections to users by the `sub` claim | `SubjectUserIdProvider` in the same file |
| Sends to all connections of a user | `Realtime/SignalRDeliveryHandler.cs` |
| Queue consumer in the same process | `Realtime/Program.cs` |
| Client | `Realtime/wwwroot/app.js` |

`Clients.User(userId)` reaches every tab and browser of that user. The server chooses the user from the message, and the hub takes the connection's user from its token, so a client cannot listen for somebody else.

## What "delivered" means here

The delivery status after success is `Dispatched`. SignalR returns no information about whether the user was connected or whether a client received the message. If nobody is connected, the call also succeeds. The system therefore never says "received", and treats the inbox as the reliable part and SignalR as the fast part.

A client acknowledgement would be possible (SignalR supports results from a single client). It would prove that JavaScript received the message, not that a person saw it. `IsRead` is the more useful signal.

## Reconnecting and catching up

SignalR does not store messages for absent clients. The client in `app.js` does this:

1. Connect and register the handler **first**.
2. Read the inbox. Anything created in between arrives through one of the two ways, or both.
3. Ignore ids that are already known.
4. After a reconnection, ask for `sinceUtc = newest known − 5 minutes`. The overlap covers transactions that committed slightly out of order.
5. Reconnect with growing, randomised delays, so that thousands of clients do not return in the same second after a restart.

![Demo client](images/demo-client.png)

## Several instances

![Scaling](diagrams/12-signalr-scaling.svg)

RabbitMQ gives each message to *one* instance, usually not the one that holds the user's connection. Two things are needed:

**A backplane.** With Redis, the consuming instance publishes the message, and every instance sends it to its own connections of that user. Set `SignalR:RedisBackplane`; no code changes.

**Sticky sessions.** Connecting takes two requests, "negotiate" and then the WebSocket. Both must reach the same instance, otherwise the second returns `404`. (The alternative is WebSockets only, with `skipNegotiation`.)

```bash
docker compose -f docker-compose.yml -f docker-compose.scaleout.yml up --build
```

**Tested here** with two instances, eight browser clients and the load balancer. The clients were spread over both instances (2 and 6), each instance consumed 24 of 48 messages, and all eight clients received all six of theirs. Then one instance was killed. All clients were connected to the other within about 2 seconds, and nothing was missing or shown twice.

Two mistakes appeared during that test, and both are easy to repeat:

- nginx with `hash … consistent` was not sticky. It hashes server *names*, and Docker gives both containers the same name.
- Without `proxy_connect_timeout`, nginx waited so long for the dead instance that recovery took 38 seconds.

## Failure scenarios

| Failure | Effect |
|---|---|
| Browser offline | Inbox after reconnecting |
| Instance crashes | Its clients reconnect elsewhere; unacknowledged messages are redelivered |
| Redis down (scale-out only) | Sending fails with `RedisConnectionException`, even for users on the same instance. The delivery goes through the retry queues; tested, it was dispatched after Redis returned. A long outage uses up the attempts, and the inbox remains. |
| Token expired | The connection stays open until it breaks. `accessTokenFactory` must then supply a fresh token. `CloseOnAuthenticationExpiration` can end it earlier. |

## Alternatives and scale

Redis Pub/Sub sends every message to every instance, so traffic grows with the number of instances. Beyond a few dozen, use **Azure SignalR Service**, which holds the connections itself, or route by user: record which instance holds a user and publish to that instance's own queue.

Raw WebSockets would need reconnecting, fallbacks and user mapping written by hand. Server-Sent Events fit this one-way traffic well and are a reasonable simpler choice, without the backplane support.

Each connection uses memory and a socket. Plan for connection count, not for request rate, and raise the file descriptor limits of the proxy.
