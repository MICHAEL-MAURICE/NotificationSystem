Command: `e2e --notifications 400`  
Date: 2026-12-24 22:02 UTC  
Load generator: 4 logical CPUs (Intel(R) Xeon(R) Processor @ 2.10GHz), 16 GB, Ubuntu 24.04.5 LTS, .NET 10.0.16

| Deliveries expected | Succeeded | Failed | Skipped | Needed a retry | Notifications created/s | Deliveries completed/s | Largest backlog | Oldest waiting s |
|---|---|---|---|---|---|---|---|---|
| 800 | 800 | 0 | 0 | 0 | 81.0 | 57.1 | 147 | 2.0 |

| Score | Type | Channel | In the outbox p50 ms | p95 ms | End to end p50 ms | p95 ms | p99 ms |
|---|---|---|---|---|---|---|---|
| 100 | SecurityAlert | FCM | 462 | 1,567 | 2,800 | 5,057 | 5,172 |
| 100 | SecurityAlert | SignalR | 444 | 1,436 | 771 | 2,017 | 2,203 |
| 80 | ImportantAnnouncement | FCM | 426 | 1,383 | 4,555 | 6,077 | 6,203 |
| 80 | ImportantAnnouncement | SignalR | 426 | 1,383 | 1,230 | 2,295 | 2,538 |
| 60 | MentionCreated | FCM | 432 | 1,252 | 6,921 | 7,923 | 8,133 |
| 60 | MentionCreated | SignalR | 432 | 1,252 | 2,036 | 4,141 | 4,295 |
| 50 | CommentCreated | FCM | 586 | 1,344 | 7,699 | 8,300 | 8,382 |
| 50 | CommentCreated | SignalR | 549 | 1,285 | 3,449 | 4,383 | 4,474 |
| 30 | SystemNotification | FCM | 662 | 1,944 | 10,520 | 11,035 | 11,218 |
| 30 | SystemNotification | SignalR | 646 | 1,892 | 4,551 | 5,865 | 5,941 |
| 20 | LikeReceived | FCM | 790 | 2,175 | 10,886 | 11,488 | 11,583 |
| 20 | LikeReceived | SignalR | 790 | 2,175 | 4,770 | 5,971 | 6,030 |

