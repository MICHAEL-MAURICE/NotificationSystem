Command: `priority`  
Date: 2026-12-24 21:54 UTC  
Load generator: 4 logical CPUs (Intel(R) Xeon(R) Processor @ 2.10GHz), 16 GB, Ubuntu 24.04.5 LTS, .NET 10.0.16

Broker: RabbitMQ 4.3.9

**classic queue**

| Backlog of 800, prefetch 1: priority | First position | Last position |
|---|---|---|
| 3 | 1 | 200 |
| 2 | 201 | 400 |
| 1 | 401 | 600 |
| 0 | 601 | 800 |

| Prefetch | Low-priority messages handled before the urgent one |
|---|---|
| 1 | 1 |
| 16 | 16 |
| 100 | 100 |

| Sustained urgent load: messages handled | Prefetch | Low-priority waiting | Low-priority handled | Position of the first one |
|---|---|---|---|---|
| 3,000 | 1 | 200 | 0 | never |
| 3,000 | 16 | 200 | 0 | never |

**quorum queue**

| Backlog of 800, prefetch 1: priority | First position | Last position |
|---|---|---|
| 3 | 1 | 200 |
| 2 | 201 | 400 |
| 1 | 401 | 600 |
| 0 | 601 | 800 |

| Prefetch | Low-priority messages handled before the urgent one |
|---|---|
| 1 | 1 |
| 16 | 16 |
| 100 | 100 |

| Sustained urgent load: messages handled | Prefetch | Low-priority waiting | Low-priority handled | Position of the first one |
|---|---|---|---|---|
| 3,000 | 1 | 200 | 0 | never |
| 3,000 | 16 | 200 | 0 | never |

