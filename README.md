# ERPBridge

An integration service that keeps an ERP in sync with the systems around it: an e-commerce store, a shipping carrier and an accounting system. Built with C# / .NET 8, ASP.NET Core, EF Core, SQL Server, Angular and Docker.

## The problem

A mid-sized distributor runs its orders, stock and invoicing in an ERP. Orders arrive from the web store, shipments go to a carrier, and invoices go to the accounting system. Today these are moved by scripts that fail silently:

- a store order is sometimes imported twice after a timeout, so stock is reserved twice and the customer is invoiced twice;
- a malformed order or a carrier outage loses records, and nobody notices until a customer calls;
- finance only finds out that the ledger and the ERP disagree at month end, by hand, in a spreadsheet.

ERPBridge replaces those scripts. It syncs automatically, never writes the same record twice, puts every failure somewhere a person can see it and replay it, records who did what, and produces a daily reconciliation report that lists every difference between the ERP and the outside systems.

## What it does

- **Inbound sync.** Pulls new store orders with a checkpoint, validates them, and in one database transaction writes the order and its lines, reserves stock, creates the shipment and invoice records, and queues the outbound messages (transactional outbox). Every order carries an idempotency key, so duplicate deliveries and concurrent imports write it once.
- **Outbound sync.** Delivers shipments to the carrier and invoices to accounting from the outbox, with an `Idempotency-Key` header on every request. Transient failures (timeouts, 5xx, 429, unreadable responses) are retried with exponential backoff and jitter; permanent ones (4xx) are not.
- **Dead letters and replay.** After the retry limit, or on a permanent error, the message goes to a dead-letter table with its payload, error and attempt count. Operators replay one, a selection or all of them from the portal. An outbound replay sends the same idempotency key again, so a request that actually got through the first time cannot create a duplicate.
- **Daily reconciliation.** Compares ERP orders, shipments and invoices with the store, carrier and accounting systems and reports records missing on either side, duplicates and amount mismatches. Each report downloads as CSV.
- **Portal.** Angular app with Admin, Operator and Viewer roles: dashboard with success rate, latency and throughput; filterable sync log; dead-letter queue with replay; reconciliation reports; audit trail.
- **Audit trail.** Logins, replays, resolutions, reconciliation runs and exports, channel pause and resume, and role changes are recorded with the user, written in the same transaction as the change.
- **Mock partner systems.** Three small services stand in for the store, carrier and accounting system. Each can inject timeouts, HTTP 500s, bad payloads, duplicate deliveries and full outages on demand, so failure handling can be tested at volume.

## Architecture

```mermaid
flowchart LR
    subgraph Partners["Partner systems (mock services with fault injection)"]
        Store["Store<br/>orders feed"]
        Ship["Shipping carrier<br/>Idempotency-Key"]
        Acct["Accounting<br/>Idempotency-Key"]
    end

    subgraph Bridge["ERPBridge API (ASP.NET Core, .NET 8)"]
        Pull["Store pull worker<br/>checkpoint, validation"]
        Import["Order importer<br/>one transaction"]
        Pump["Outbox pump<br/>retry + backoff"]
        Replay["Replay service"]
        Recon["Reconciliation<br/>daily scheduler"]
        Api["REST API<br/>JWT roles, audit"]
    end

    subgraph DB["SQL Server 2022 (or PostgreSQL)"]
        Erp[("erp: orders, lines,<br/>inventory, shipments, invoices")]
        Sync[("sync: outbox, processed keys,<br/>dead letters, sync log")]
        App[("app: users, audit,<br/>reconciliation runs")]
    end

    Portal["Angular portal<br/>(nginx)"]

    Store -- "GET /api/orders" --> Pull --> Import
    Import -- "order + outbox + key<br/>(single commit)" --> Erp
    Import --> Sync
    Pump -- "claim due messages" --> Sync
    Pump -- "POST shipment" --> Ship
    Pump -- "POST invoice" --> Acct
    Pump -. "retries exhausted / 4xx" .-> Sync
    Replay -. "re-fetch order / re-send same key" .-> Sync
    Recon -- "list by date" --> Store & Ship & Acct
    Recon --> App
    Portal -- "/api" --> Api
    Api --> Sync & App & Erp
```

The pieces that keep data correct:

| Risk | Mechanism |
|---|---|
| Same order imported twice (duplicate delivery, retry, two workers) | `ProcessedMessages` table with a unique idempotency key written in the same transaction as the order, plus unique `(SourceSystem, ExternalOrderId)` |
| Order saved but shipment never sent (crash between the two) | Transactional outbox: the outbound messages commit with the order or not at all |
| Retry after a timeout creates a second shipment or invoice | `Idempotency-Key` on every outbound call; the partner returns the original record for a repeated key |
| Two dispatchers send the same message | Messages are claimed with a conditional update (`WHERE Status = Pending AND lock expired`), so only one claim wins |
| Stock oversold under concurrency | Reservations are single conditional `UPDATE ... WHERE OnHand - Reserved >= qty`, taken in product order to avoid deadlocks |
| Failures disappear | Dead-letter table, sync log for every attempt, portal replay with audit |

## Run it

Requires Docker. One command starts SQL Server, the three mock partner systems, the API and the portal:

```bash
docker compose up -d --build
```

Then open http://localhost:8080 and sign in. These demo accounts are seeded for local use only:

| User | Password | Can |
|---|---|---|
| `admin` | `Admin#2026` | everything, including pause/resume channels, roles and the audit trail |
| `operator` | `Operator#2026` | read, replay and resolve dead letters, run reconciliation |
| `viewer` | `Viewer#2026` | read only |

The demo stack keeps generating store orders and injects a small rate of faults, so dead letters show up within a minute or two. Swagger is at http://localhost:5080/swagger when the API runs in Development.

To run the same stack on PostgreSQL instead of SQL Server:

```bash
docker compose -f docker-compose.yml -f docker-compose.postgres.yml up -d --build
```

Local development without Docker for the app itself: start a database (`docker compose up -d db`), then `dotnet run` the three projects under `src/Mocks` and `src/ErpBridge.Api`, and `npm start` in `web/portal` (it proxies `/api` to port 5080).

## Screenshots

| | |
|---|---|
| ![Dashboard](docs/screenshots/02-dashboard.png) **Dashboard**: success rates, latency and retries per system after the 10,000-order run | ![Dead-letter detail](docs/screenshots/05-dead-letter-detail.png) **Dead letter**: error, payload, replay history, replay or resolve with a note |
| ![Sync log](docs/screenshots/03-sync-log.png) **Sync log**: every attempt, filterable, linked by correlation id | ![Reconciliation report](docs/screenshots/07-reconciliation-report.png) **Reconciliation**: every difference with both values, CSV download |
| ![Audit trail](docs/screenshots/08-audit-trail.png) **Audit trail**: who replayed, exported or changed what | ![Login](docs/screenshots/01-login.png) **Sign in** with role-based access |


## Measured results

All numbers below were measured, not estimated. Database: **SQL Server 2022** (RTM-CU28) in Docker, on one Apple M4 laptop, with the amd64 SQL Server image running under Rosetta emulation. Full reports, raw JSON and an explanation of each number are in [docs/results](docs/results/).

**The test:** 10,000 store orders at 50 per second, with about **10% injected failures** on every request and feed item (3% timeouts, 4% HTTP 500, 2% bad payloads or garbled responses, 1% duplicate deliveries), plus a **45-second full outage** of the accounting system partway through. When the pipeline had drained, an operator replayed all open dead letters, 45 differences were planted in the partner systems, and reconciliation ran.

| Measure | Result |
|---|---:|
| Orders imported into the ERP and fully synced (shipment and invoice confirmed) | **9,996 of 10,000** |
| The other 4 orders | still in the dead-letter queue with the reason (see below) |
| Duplicate records created, in the ERP or the partner systems | **0** |
| Duplicates prevented: inbound (repeated store deliveries) / outbound (retries the partner had already processed) | **93 / 1,003** |
| Records that reached the dead-letter table | **1,655** (222 invalid store orders, 1,433 invoices that ran out of retries during the outage) |
| Recovered by one replay | **1,650** (+1 closed automatically by a later clean delivery) |
| End-to-end latency, store order to shipment and invoice confirmed, orders never dead-lettered (8,345) | **p50 1.45 s, p95 9.84 s** |
| End-to-end latency, all orders, including those waiting for the operator's replay | p50 1.91 s, **p95 124 s** |
| Reconciliation: differences found vs injected | **49 of 49, 0 false positives** (45 planted + 4 real gaps) |

What the less flattering numbers mean:

- **p95 of 124 s over all orders.** 16.5% of orders went through the dead-letter table and waited for the single replay at the end of the run. That number measures time waiting for a person, which is why the normal path is reported separately.
- **4 orders not synced.** Their replay re-fetched the order while the store's 2% bad-payload fault was still on, so the copy failed validation again (4 of 222 is about 2%). They stay visible in the queue with the error; a second replay recovers them once the source is clean.
- **The first run was slower.** With the original 8 outbound consumers, normal-path latency was p50 11.5 s / p95 29.9 s, because the outbox could not keep up with 100 messages per second plus outage retries. The partner calls themselves took about 10 ms. Raising the consumers to 32 brought it down to the numbers above; both runs are in [docs/results](docs/results/).


## Tests

| Suite | Tests | Passed | Runs against |
|---|---:|---:|---|
| Unit (`tests/ErpBridge.UnitTests`) | 66 | 66 (100%) | in memory |
| Integration (`tests/ErpBridge.IntegrationTests`) | 27 | 27 (100%) on SQL Server 2022 | real database in Testcontainers, real mock services |
| Integration, same suite | 27 | 27 (100%) on PostgreSQL 17 | real database in Testcontainers, real mock services |

CI runs the unit tests, the integration suite on both databases, the portal build and a Docker Compose smoke test on every push. Integration tests cover the transactional import, duplicate and concurrent deliveries, retry after a timeout that was actually processed, outage to dead letter to replay, rejected requests, role checks, audit entries and CSV export. Every requirement maps to its tests in the [traceability matrix](docs/traceability-matrix.md).

```bash
dotnet test tests/ErpBridge.UnitTests
dotnet test tests/ErpBridge.IntegrationTests                            # SQL Server (needs Docker)
ERPBRIDGE_TEST_DB=Postgres dotnet test tests/ErpBridge.IntegrationTests # PostgreSQL
```

To reproduce the load test on a fresh stack:

```bash
docker compose down -v
STORE_SEED_ORDERS=0 STORE_AUTOGENERATE_MS=0 docker compose up -d --build
dotnet run --project tools/ErpBridge.LoadTest -c Release -- --orders 10000 --rate 50
```


## Project layout

```
src/
  ErpBridge.Core/                 domain, EF Core context, sync engine, reconciliation, security
  ErpBridge.Infrastructure/       database provider wiring (SQL Server or PostgreSQL)
  ErpBridge.Migrations.SqlServer/ EF Core migrations for SQL Server
  ErpBridge.Migrations.Postgres/  EF Core migrations for PostgreSQL
  ErpBridge.Api/                  REST API, JWT auth, background workers
  Mocks/                          store, shipping and accounting mock services with fault injection
tests/
  ErpBridge.UnitTests/            xUnit
  ErpBridge.IntegrationTests/     xUnit + Testcontainers (real SQL Server / PostgreSQL)
tools/
  ErpBridge.LoadTest/             load and fault test that produced the numbers above
web/portal/                       Angular portal
docs/                             requirements, traceability matrix, test plan, results
```

## Documentation

- [Requirements](docs/requirements.md): 28 requirements with risk class and acceptance criteria
- [Traceability matrix](docs/traceability-matrix.md): each requirement mapped to the tests that verify it
- [Test plan](docs/test-plan.md): approach, environments, entry and exit criteria
- [Load test results](docs/results/)

## Known limitations

1. **One API instance at a time.** Outbound dispatch is safe to scale out (messages are claimed atomically), but the store pull checkpoint and the daily reconciliation scheduler have no leader election. Two API instances would both pull the same store pages (the idempotency keys stop duplicates, but the work is wasted) and both run the nightly reconciliation. Running more than one instance needs a lease table or a distributed lock first.
2. **Partners are mocks, and inbound is polling only.** The store, carrier and accounting services are stand-ins with simple JSON contracts and API-key-free access. Real partner APIs bring OAuth, rate limits, webhooks and their own idempotency rules, and each would need its own adapter. Because the store is polled every second, inbound latency can never be lower than the poll interval, and a webhook would be the better design for a real store.
3. **Measured on a laptop, with emulation.** The numbers above come from one MacBook (Apple M4) running everything in Docker Desktop, with the SQL Server image (amd64 only) running under Rosetta emulation. They show that the failure handling is correct at 10,000 orders, not how fast it would be on server hardware. Reconciliation also loads one business day per system into memory, which is fine for tens of thousands of records a day but would need paging by key range at millions.
