# Load and fault test results

Two runs of `tools/ErpBridge.LoadTest` against the Docker Compose stack on **SQL Server 2022** (RTM-CU28, 16.0.4335.5), each on a fresh database volume. Both runs used the same load and faults: 10,000 store orders at 50 per second, about 10% injected failures per request or feed item (3% timeouts, 4% HTTP 500, 2% bad payloads or garbled responses, 1% duplicate deliveries), plus a 45-second full outage of the accounting system 40% of the way in. After the pipeline drained, an operator replayed all open dead letters, the test tampered with partner data, and reconciliation ran.

The only difference between the runs is the number of outbound consumers.

| | [Run 1: 8 consumers](01-baseline-8-consumers.md) | [Run 2: 32 consumers (current default)](02-tuned-32-consumers.md) |
|---|---:|---:|
| Orders imported and fully synced | 9,995 of 10,000 | 9,996 of 10,000 |
| Duplicate records created (ERP / partners) | 0 / 0 | 0 / 0 |
| Duplicates prevented, inbound / outbound | 104 / 1,066 | 93 / 1,003 |
| Dead-lettered | 1,655 | 1,655 |
| Recovered by replay | 1,648 | 1,650 |
| Still open after one replay | 5 | 4 |
| End to end p50 / p95, orders never dead-lettered | 11.47 s / 29.93 s | **1.45 s / 9.84 s** |
| End to end p50 / p95, all orders | 12.56 s / 148.67 s | 1.91 s / 124.19 s |
| Reconciliation mismatches found / expected | 50 / 50 | 49 / 49 |

## What run 1 showed

Partner calls were fast (7 to 11 ms on average), but end-to-end latency grew from about 2 s to 10 to 17 s while the run went on. The sync log showed the time was spent waiting in the outbox, not in the partner systems. Eight consumers topped out at roughly 130 delivery attempts per second, and the load needed 100 new messages per second plus retries; most of the 9,829 accounting retries came from the outage. Raising `Sync:OutboxParallelism` to 32 removed the queue. It is now the default.

## Reading the numbers

- **The p95 over all orders is about two minutes, and that is expected.** About 1,650 orders (16.5%) went through the dead-letter table: 1,433 invoices exhausted their five attempts during the outage, and 222 store orders failed validation. They were only replayed after the whole run had drained, two to three minutes later, because the test replays once at the end the way an operator would. Their latency measures how long they waited for a person, not how long the sync takes. The normal-path row excludes them.
- **Why 1,433 invoices dead-lettered during a 45 s outage.** Retries back off 1, 2, 4 and 8 s, so an invoice gives up about 15 s after its first attempt. Every invoice created in the first ~30 s of the outage used all its attempts while accounting was down. At 50 orders per second that is about 1,500 invoices. Shipping was not affected, and every one of these invoices was recovered by replay.
- **The 4 still-open dead letters are correct behaviour.** They were replayed once, but the store's 2% bad-payload fault was still on during the replay, so the re-fetched copy was corrupted again: 4 of 222 is 1.8%. The integration test `Bad_payload_is_dead_lettered_and_replay_recovers_it_once_the_source_is_clean` shows a replay succeeds once the source is clean.
- **Injected counters are a little higher than what the ERP saw.** The store mock counts a bad payload or duplicate when it builds a feed page, including pages whose response an injected timeout then withheld; the importer fetches those pages again and the faults are rolled again. In run 2 the mock built 230 bad payloads and 97 duplicates, and the importer received 222 bad payloads (all dead-lettered) and 93 duplicates (all blocked).
- **Outbound duplicates prevented** counts the times a partner received an `Idempotency-Key` it had already processed and returned the original record instead of creating a new one. That happens after injected timeouts, where the partner processed the request but the response never arrived.
- **Reconciliation expected values are worked out independently.** The test compares the raw data itself (store orders against ERP orders; ERP shipments and invoices against the partner lists) before tampering, then adds the exact keys it tampered with. Reconciliation found every one with no false positives in both runs.

## Environment

One Apple M4 laptop (10 cores, 16 GB). Everything ran in Docker Desktop (8 GB, 10 CPUs). The SQL Server image is amd64 only and ran under Rosetta emulation. In run 1, a .NET Release build overlapped the first minute; run 2 had nothing else running. These numbers show behaviour under failure at volume, not production throughput.

Each run's full report (markdown) and raw data (JSON) are in this folder.
