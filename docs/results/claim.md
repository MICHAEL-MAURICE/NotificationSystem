Command: `claim`  
Date: 2026-12-24 21:53 UTC  
Load generator: 4 logical CPUs (Intel(R) Xeon(R) Processor @ 2.10GHz), 11 GB, Ubuntu 24.04.5 LTS, .NET 10.0.16

| Waiting messages | Claim p50 ms | Claim p95 ms | Naive select p50 ms | Naive select p95 ms |
|---|---|---|---|---|
| 10,000 | 14.9 | 33.2 | 13.7 | 21.7 |
| 100,000 | 16.6 | 42.4 | 35.4 | 52.5 |
| 500,000 | 11.1 | 14.2 | 132 | 182 |

