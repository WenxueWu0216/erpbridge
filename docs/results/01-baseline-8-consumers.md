# Load and fault test: 10,000 orders

- Run: 2026-12-12 20:53 to 20:58 UTC
- Database: **SqlServer** (Microsoft SQL Server 2022 (RTM-CU28-GDR) (KB5133578) - 16.0.4335.5 (X64))
- Environment: Apple M4 (10 cores, 16 GB) laptop; everything in Docker Desktop (8 GB, 10 CPUs) via docker compose; SQL Server 2022 is an amd64 image running under Rosetta emulation
- Configuration: 8 outbound consumers (`Sync:OutboxParallelism = 8`, the original default). Note: a .NET Release build ran on the same machine for about the first minute of this run, which adds some noise to the early latency samples.
- Load: 10,000 orders at 50/s (generation took 200 s)
- Injected failure rates per request/item: timeout 3%, HTTP 500 4%, bad payload 2%, duplicate delivery 1% (total 10%)
- Plus a 45 s full outage of the accounting system at 40% of the run

## Sync results

| Metric | Value |
|---|---:|
| Orders generated in the store | 10,000 |
| Orders imported into the ERP | 9,995 |
| Orders fully synced (shipment + invoice confirmed) | 9,995 |
| Shipments delivered to carrier / invoices posted | 9,995 / 9,995 |
| Requests to partner systems / request-level faults injected | 32,747 / 11,911 |
| Item-level faults injected (bad payloads, duplicate deliveries) | 752 |
| Retry attempts logged | 10,842 |
| Duplicates prevented, inbound (idempotency key) | 104 |
| Duplicates prevented, outbound (partner answered a repeated Idempotency-Key) | 1,066 |
| Duplicate records that got through (ERP orders / partner records) | 0 / 0 |
| Records that reached the dead-letter table | 1,655 |
| Recovered by replay | 1,648 of 1,653 replayed |
| Closed as superseded (a later good delivery arrived) | 2 |
| Still open after replay | 5 |
| Time to drain after the last order / after replay | 18 s / 57 s |

### Dead letters by cause

| System | Reason | Created | Recovered by replay | Superseded | Still open |
|---|---|---:|---:|---:|---:|
| Store | Validation | 196 | 189 | 2 | 5 |
| Accounting | RetriesExhausted | 1,459 | 1,459 | 0 | 0 |

Still open (first 20):

- `Store SO-29883124670: Customer email is missing or invalid.`
- `Store SO-29883125644: Line 1: quantity must be positive (was -3). Order total 513.60 does not match the sum of its lines -513.60.`
- `Store SO-29883126999: Line 1: quantity must be positive (was -2). Order total 1125.30 does not match the sum of its lines 293.50.`
- `Store SO-29883127833: Order total 500.95 does not match the sum of its lines 490.95.`
- `Store SO-29883130666: Line 1: unknown SKU 'SKU-9999'.`

## Latency

End to end = order placed in the store until both the shipment and the invoice are confirmed by the partner systems.

| Path | Orders / messages | p50 | p95 | p99 | max |
|---|---:|---:|---:|---:|---:|
| End to end, all completed orders | 9,995 | 12.56 s | 148.67 s | 168.13 s | 231.49 s |
| End to end, orders never dead-lettered | 8,345 | 11.47 s | 29.93 s | 42.04 s | 56.53 s |
| End to end, orders recovered by replay | 1,650 | 141.77 s | 177.38 s | 223.92 s | 231.49 s |
| Store order placed to ERP import | 9,806 | 875 ms | 2.67 s | 4.38 s | 6.04 s |
| Outbox to carrier confirmed | 9,995 | 7.27 s | 16.44 s | 26.97 s | 44.69 s |
| Outbox to accounting confirmed | 8,536 | 9.86 s | 28.38 s | 41.12 s | 56.06 s |

## Reconciliation

Injected before the run: 45 deliberate changes in the partner systems (accounting: 10 deleted, 5 duplicated, 15 amounts changed; shipping: 10 deleted, 5 duplicated), plus 5 real gaps left by unrecovered failures (worked out independently from the raw data).

| Mismatch type | Expected | Found |
|---|---:|---:|
| MissingInErp | 5 | 5 |
| MissingInExternal | 20 | 20 |
| Duplicate | 10 | 10 |
| AmountMismatch | 15 | 15 |
| **Total** | **50** | **50** |

Matched 50 of 50 expected; 0 missed; 0 unexpected. Reconciliation took 15.1 s (run ids: 1).

## Raw counters from the mock systems

- **store**: faults.badPayloads=208, faults.duplicates=112, faults.errors500=19, faults.timeouts=17, feed.ordersDelivered=10,353, orders.generated=10,000, requests=418
- **shipping**: faults.badPayloads=221, faults.errors500=447, faults.timeouts=343, idempotency.replaysAnswered=552, records.created=9,995, requests=11,025
- **accounting**: faults.badPayloads=211, faults.errors500=426, faults.outageRejections=10,349, faults.timeouts=310, idempotency.replaysAnswered=514, records.created=9,995, requests=21,304
