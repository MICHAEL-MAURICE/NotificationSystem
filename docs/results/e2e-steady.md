Command: `e2e --notifications 900 --rate 30`  
Date: 2026-12-24 21:59 UTC  
Load generator: 4 logical CPUs (Intel(R) Xeon(R) Processor @ 2.10GHz), 16 GB, Ubuntu 24.04.5 LTS, .NET 10.0.16

| Deliveries expected | Succeeded | Failed | Skipped | Needed a retry | Notifications created/s | Deliveries completed/s | Largest backlog | Oldest waiting s |
|---|---|---|---|---|---|---|---|---|
| 1,800 | 1,800 | 0 | 0 | 0 | 29.8 | 58.7 | 62 | 1.0 |

| Score | Type | Channel | In the outbox p50 ms | p95 ms | End to end p50 ms | p95 ms | p99 ms |
|---|---|---|---|---|---|---|---|
| 100 | SecurityAlert | FCM | 562 | 1,036 | 624 | 1,085 | 1,136 |
| 100 | SecurityAlert | SignalR | 562 | 1,036 | 586 | 1,058 | 1,105 |
| 80 | ImportantAnnouncement | FCM | 543 | 1,014 | 635 | 1,081 | 1,147 |
| 80 | ImportantAnnouncement | SignalR | 543 | 1,014 | 589 | 1,051 | 1,117 |
| 60 | MentionCreated | FCM | 550 | 1,013 | 720 | 1,175 | 1,238 |
| 60 | MentionCreated | SignalR | 550 | 1,013 | 633 | 1,102 | 1,164 |
| 50 | CommentCreated | FCM | 571 | 1,026 | 825 | 1,241 | 1,293 |
| 50 | CommentCreated | SignalR | 571 | 1,026 | 719 | 1,156 | 1,207 |
| 30 | SystemNotification | FCM | 576 | 1,020 | 853 | 1,291 | 1,334 |
| 30 | SystemNotification | SignalR | 568 | 1,016 | 737 | 1,177 | 1,231 |
| 20 | LikeReceived | FCM | 564 | 1,020 | 898 | 1,349 | 1,405 |
| 20 | LikeReceived | SignalR | 564 | 1,020 | 787 | 1,240 | 1,292 |

