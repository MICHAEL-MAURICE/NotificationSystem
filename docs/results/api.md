Command: `api --seconds 8`  
Date: 2026-12-24 21:57 UTC  
Load generator: 4 logical CPUs (Intel(R) Xeon(R) Processor @ 2.10GHz), 16 GB, Ubuntu 24.04.5 LTS, .NET 10.0.16

| Clients | Recipients per request | Requests/s | p50 ms | p95 ms | p99 ms | Errors |
|---|---|---|---|---|---|---|
| 1 | 1 | 36.6 | 26.5 | 51.3 | 62.9 | 0 |
| 4 | 1 | 95.3 | 42.3 | 69.5 | 86.2 | 0 |
| 16 | 1 | 133 | 114 | 188 | 254 | 0 |
| 1 | 100 | 2.0 | 447 | 1,282 | 1,282 | 0 |
