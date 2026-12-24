Command: `e2e --notifications 200 --recipients 20 --devices 3`  
Date: 2026-12-24 22:00 UTC  
Load generator: 4 logical CPUs (Intel(R) Xeon(R) Processor @ 2.10GHz), 16 GB, Ubuntu 24.04.5 LTS, .NET 10.0.16

| Deliveries expected | Succeeded | Failed | Skipped | Needed a retry | Notifications created/s | Deliveries completed/s | Largest backlog | Oldest waiting s |
|---|---|---|---|---|---|---|---|---|
| 8,000 | 8,000 | 0 | 0 | 0 | 21.6 | 179 | 5,600 | 30.9 |

| Score | Type | Channel | In the outbox p50 ms | p95 ms | End to end p50 ms | p95 ms | p99 ms |
|---|---|---|---|---|---|---|---|
| 100 | SecurityAlert | FCM | 1,102 | 2,478 | 3,430 | 3,768 | 3,933 |
| 100 | SecurityAlert | SignalR | 1,102 | 2,478 | 2,455 | 2,926 | 3,061 |
| 80 | ImportantAnnouncement | FCM | 1,927 | 4,455 | 10,999 | 12,338 | 12,488 |
| 80 | ImportantAnnouncement | SignalR | 2,062 | 4,455 | 7,258 | 9,297 | 9,810 |
| 60 | MentionCreated | FCM | 7,577 | 9,283 | 18,744 | 19,776 | 19,989 |
| 60 | MentionCreated | SignalR | 5,614 | 9,283 | 12,577 | 14,869 | 15,009 |
| 50 | CommentCreated | FCM | 14,749 | 16,097 | 26,597 | 27,291 | 27,514 |
| 50 | CommentCreated | SignalR | 10,249 | 12,434 | 17,407 | 19,917 | 20,092 |
| 30 | SystemNotification | FCM | 22,263 | 23,038 | 33,112 | 35,010 | 35,173 |
| 30 | SystemNotification | SignalR | 15,161 | 17,174 | 22,343 | 24,654 | 24,880 |
| 20 | LikeReceived | FCM | 29,528 | 31,021 | 37,728 | 40,078 | 40,261 |
| 20 | LikeReceived | SignalR | 20,010 | 22,769 | 27,698 | 29,596 | 29,727 |

