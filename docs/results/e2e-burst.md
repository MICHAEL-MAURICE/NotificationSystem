Command: `e2e --notifications 3000 --duplicates 300`  
Date: 2026-12-24 21:58 UTC  
Load generator: 4 logical CPUs (Intel(R) Xeon(R) Processor @ 2.10GHz), 16 GB, Ubuntu 24.04.5 LTS, .NET 10.0.16

| Deliveries expected | Succeeded | Failed | Skipped | Needed a retry | Notifications created/s | Deliveries completed/s | Largest backlog | Oldest waiting s |
|---|---|---|---|---|---|---|---|---|
| 6,000 | 6,000 | 0 | 0 | 0 | 162 | 169 | 1,530 | 17.2 |

| Score | Type | Channel | In the outbox p50 ms | p95 ms | End to end p50 ms | p95 ms | p99 ms |
|---|---|---|---|---|---|---|---|
| 100 | SecurityAlert | FCM | 574 | 1,623 | 1,214 | 2,126 | 2,620 |
| 100 | SecurityAlert | SignalR | 502 | 1,228 | 887 | 1,447 | 1,619 |
| 80 | ImportantAnnouncement | FCM | 888 | 3,271 | 2,231 | 4,334 | 4,595 |
| 80 | ImportantAnnouncement | SignalR | 611 | 1,733 | 1,442 | 2,475 | 2,987 |
| 60 | MentionCreated | FCM | 1,080 | 6,518 | 12,338 | 16,534 | 16,687 |
| 60 | MentionCreated | SignalR | 752 | 2,037 | 4,846 | 8,058 | 8,280 |
| 50 | CommentCreated | FCM | 1,423 | 9,914 | 14,186 | 16,945 | 17,571 |
| 50 | CommentCreated | SignalR | 1,098 | 4,339 | 5,749 | 8,476 | 8,853 |
| 30 | SystemNotification | FCM | 1,572 | 12,563 | 22,159 | 28,431 | 28,815 |
| 30 | SystemNotification | SignalR | 1,211 | 6,580 | 15,242 | 21,476 | 21,871 |
| 20 | LikeReceived | FCM | 11,189 | 16,706 | 23,691 | 28,601 | 29,024 |
| 20 | LikeReceived | SignalR | 1,366 | 7,728 | 15,727 | 21,679 | 22,063 |

| Messages published again | Handled/s | Additional delivery attempts |
|---|---|---|
| 300 | 492 | 0 |

