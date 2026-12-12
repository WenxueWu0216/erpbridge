# Load and fault test: 10,000 orders

- Run: 2026-12-12 20:59 to 21:03 UTC
- Database: **SqlServer** (Microsoft SQL Server 2022 (RTM-CU28-GDR) (KB5133578) - 16.0.4335.5 (X64))
- Environment: Apple M4 (10 cores, 16 GB) laptop; everything in Docker Desktop (8 GB, 10 CPUs) via docker compose; SQL Server 2022 is an amd64 image running under Rosetta emulation
- Configuration: 32 outbound consumers (`Sync:OutboxParallelism = 32`, set through the `Sync__OutboxParallelism` environment variable; now the default). No builds or tests ran on the machine during this run.
- Load: 10,000 orders at 50/s (generation took 200 s)
- Injected failure rates per request/item: timeout 3%, HTTP 500 4%, bad payload 2%, duplicate delivery 1% (total 10%)
- Plus a 45 s full outage of the accounting system at 40% of the run

## Sync results

| Metric | Value |
|---|---:|
| Orders generated in the store | 10,000 |
| Orders imported into the ERP | 9,996 |
| Orders fully synced (shipment + invoice confirmed) | 9,996 |
| Shipments delivered to carrier / invoices posted | 9,996 / 9,996 |
| Requests to partner systems / request-level faults injected | 31,347 / 10,584 |
| Item-level faults injected (bad payloads, duplicate deliveries) | 704 |
| Retry attempts logged | 9,500 |
| Duplicates prevented, inbound (idempotency key) | 93 |
| Duplicates prevented, outbound (partner answered a repeated Idempotency-Key) | 1,003 |
| Duplicate records that got through (ERP orders / partner records) | 0 / 0 |
| Records that reached the dead-letter table | 1,655 |
| Recovered by replay | 1,650 of 1,654 replayed |
| Closed as superseded (a later good delivery arrived) | 1 |
| Still open after replay | 4 |
| Time to drain after the last order / after replay | 6 s / 42 s |

### Dead letters by cause

| System | Reason | Created | Recovered by replay | Superseded | Still open |
|---|---|---:|---:|---:|---:|
| Store | Validation | 222 | 217 | 1 | 4 |
| Accounting | RetriesExhausted | 1,433 | 1,433 | 0 | 0 |

Still open (first 20):

- `Store SO-29883534271: Order total 296.15 does not match the sum of its lines 286.15.`
- `Store SO-29883537270: Line 1: quantity must be positive (was -1). Order total 9.50 does not match the sum of its lines -9.50.`
- `Store SO-29883537391: Line 1: quantity must be positive (was -3). Order total 1207.70 does not match the sum of its lines 268.70.`
- `Store SO-29883541239: Order total 435.30 does not match the sum of its lines 425.30.`

## Latency

End to end = order placed in the store until both the shipment and the invoice are confirmed by the partner systems.

| Path | Orders / messages | p50 | p95 | p99 | max |
|---|---:|---:|---:|---:|---:|
| End to end, all completed orders | 9,996 | 1.91 s | 124.19 s | 135.91 s | 212.16 s |
| End to end, orders never dead-lettered | 8,345 | 1.45 s | 9.84 s | 18.52 s | 24.35 s |
| End to end, orders recovered by replay | 1,651 | 117.37 s | 147.74 s | 196.49 s | 212.16 s |
| Store order placed to ERP import | 9,779 | 1.09 s | 3.91 s | 5.80 s | 6.59 s |
| Outbox to carrier confirmed | 9,996 | 235 ms | 1.54 s | 3.62 s | 17.23 s |
| Outbox to accounting confirmed | 8,563 | 242 ms | 4.15 s | 16.99 s | 19.40 s |

## Reconciliation

Injected before the run: 45 deliberate changes in the partner systems (accounting: 10 deleted, 5 duplicated, 15 amounts changed; shipping: 10 deleted, 5 duplicated), plus 4 real gaps left by unrecovered failures (worked out independently from the raw data).

| Mismatch type | Expected | Found |
|---|---:|---:|
| MissingInErp | 4 | 4 |
| MissingInExternal | 20 | 20 |
| Duplicate | 10 | 10 |
| AmountMismatch | 15 | 15 |
| **Total** | **49** | **49** |

Matched 49 of 49 expected; 0 missed; 0 unexpected. Reconciliation took 4.4 s (run ids: 1).

## Raw counters from the mock systems

- **store**: faults.badPayloads=230, faults.duplicates=97, faults.errors500=23, faults.timeouts=11, feed.ordersDelivered=10,499, orders.generated=10,000, requests=404
- **shipping**: faults.badPayloads=196, faults.errors500=460, faults.timeouts=311, idempotency.replaysAnswered=504, records.created=9,996, requests=10,975
- **accounting**: faults.badPayloads=181, faults.errors500=396, faults.outageRejections=9,059, faults.timeouts=324, idempotency.replaysAnswered=499, records.created=9,996, requests=19,968
