Command: `publish`  
Date: 2026-12-24 21:54 UTC  
Load generator: 4 logical CPUs (Intel(R) Xeon(R) Processor @ 2.10GHz), 16 GB, Ubuntu 24.04.5 LTS, .NET 10.0.16

| Publishers | Messages | Messages/s | Batch p50 ms | Batch p95 ms | In the queues | Published twice |
|---|---|---|---|---|---|---|
| 1 | 20,000 | 2,370 | 34.5 | 77.1 | 20,000 | 0 |
| 2 | 20,000 | 3,586 | 51.0 | 95.9 | 20,000 | 0 |
| 4 | 20,000 | 6,442 | 56.2 | 101 | 20,000 | 0 |

