Command: `e2e --notifications 400`  
Date: 2026-12-24 22:01 UTC  
Load generator: 4 logical CPUs (Intel(R) Xeon(R) Processor @ 2.10GHz), 16 GB, Ubuntu 24.04.5 LTS, .NET 10.0.16

| Deliveries expected | Succeeded | Failed | Skipped | Needed a retry | Notifications created/s | Deliveries completed/s | Largest backlog | Oldest waiting s |
|---|---|---|---|---|---|---|---|---|
| 800 | 800 | 0 | 0 | 0 | 114 | 24.8 | 344 | 1.2 |

| Score | Type | Channel | In the outbox p50 ms | p95 ms | End to end p50 ms | p95 ms | p99 ms |
|---|---|---|---|---|---|---|---|
| 100 | SecurityAlert | FCM | 466 | 1,053 | 6,512 | 6,977 | 7,066 |
| 100 | SecurityAlert | SignalR | 455 | 1,051 | 909 | 1,203 | 1,417 |
| 80 | ImportantAnnouncement | FCM | 581 | 1,118 | 11,270 | 11,715 | 11,798 |
| 80 | ImportantAnnouncement | SignalR | 581 | 1,118 | 1,842 | 2,061 | 2,079 |
| 60 | MentionCreated | FCM | 570 | 1,177 | 15,980 | 19,742 | 20,349 |
| 60 | MentionCreated | SignalR | 570 | 1,177 | 3,187 | 3,685 | 3,744 |
| 50 | CommentCreated | FCM | 697 | 1,304 | 18,634 | 20,331 | 20,444 |
| 50 | CommentCreated | SignalR | 686 | 1,304 | 3,560 | 4,233 | 4,305 |
| 30 | SystemNotification | FCM | 928 | 1,535 | 24,887 | 28,117 | 28,218 |
| 30 | SystemNotification | SignalR | 928 | 1,535 | 4,164 | 4,836 | 4,911 |
| 20 | LikeReceived | FCM | 1,069 | 1,722 | 27,995 | 29,315 | 29,388 |
| 20 | LikeReceived | SignalR | 1,069 | 1,722 | 4,498 | 5,178 | 5,211 |

