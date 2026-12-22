# BankApiAbp

[![CI](https://github.com/Tsknefe/bankapi-abp/actions/workflows/ci.yml/badge.svg)](https://github.com/Tsknefe/bankapi-abp/actions/workflows/ci.yml)

A banking and payment backend built from scratch on **.NET 10** and **ABP Framework 10**. It covers customers, accounts, transfers, debit and credit cards. The focus is **correctness under concurrency and failure**: money must never be created, lost or moved twice, even when requests are retried, run in parallel or fail halfway.

> **Scope:** This is an engineering project, not a licensed payment institution. It does not connect to real payment networks and must not hold real money. The patterns used here (idempotency, locking, outbox/inbox, risk checks) are the same ones real payment systems rely on.

## Tech stack

| Area | Technology |
|---|---|
| Runtime | .NET 10, ASP.NET Core, ABP Framework 10 (DDD, layered) |
| Database | PostgreSQL 16, EF Core 10 (row locks with `SELECT … FOR UPDATE`, optimistic concurrency) |
| Cache and locking | Redis (distributed cache, distributed locks via `DistributedLock.Redis`, CVV attempt counter) |
| Messaging | RabbitMQ (ABP distributed event bus) with transactional outbox and inbox |
| Auth | OpenIddict (OAuth 2.0 / OpenID Connect), ABP permission system |
| Observability | OpenTelemetry → Collector → Tempo (traces) and Prometheus (metrics) → Grafana; Serilog |
| Tests and CI | xUnit, integration tests against real PostgreSQL, Redis and RabbitMQ; GitHub Actions |

## Architecture

```mermaid
flowchart LR
    C[Client] -->|HTTPS + Bearer token<br/>Idempotency-Key| API[HttpApi.Host<br/>rate limiting, auth]
    API --> APP[BankingAppService]

    subgraph APP_LAYER[Application layer]
        APP --> IDEM[Idempotency gate]
        APP --> LOCK[Distributed lock<br/>per account]
        APP --> RISK[Risk engine]
        APP --> RETRY[Retry on deadlock /<br/>serialization failure]
    end

    LOCK --> REDIS[(Redis)]
    IDEM --> PG[(PostgreSQL)]
    RETRY --> PG
    APP -->|same transaction| OUTBOX[Outbox table]
    OUTBOX --> MQ[[RabbitMQ]]
    MQ --> INBOX[Inbox processor]
    INBOX --> SIDE[Audit log /<br/>notification]
    SIDE --> PG

    API -.-> OTEL[OpenTelemetry]
    OTEL -.-> TEMPO[Tempo] & PROM[Prometheus]
    TEMPO -.-> GRAF[Grafana]
    PROM -.-> GRAF
```

### What happens during a transfer

```mermaid
sequenceDiagram
    participant Client
    participant API as BankingAppService
    participant Idem as Idempotency gate
    participant Redis
    participant DB as PostgreSQL

    Client->>API: POST /transfer (Idempotency-Key: k1)
    API->>Idem: TryBegin(user, "transfer", k1, hash(payload))
    alt key already completed
        Idem-->>Client: same response as the first time
    end
    API->>Redis: lock both accounts (fixed order, no deadlock)
    API->>DB: SELECT … FOR UPDATE (both rows)
    API->>DB: risk checks (daily limit, velocity) under the row lock
    API->>DB: debit + credit, transactions, ledger entries, outbox event
    API->>DB: COMMIT (one transaction)
    API->>Idem: mark k1 completed with the response
    API-->>Client: 200 OK
```

## Engineering problems and how they are solved

| Problem | Solution | Tests |
|---|---|---|
| The client times out and retries: the money must not move twice. | `Idempotency-Key` header. The first request is recorded with a payload hash; repeats return the stored response. A different payload with the same key is rejected. | `IdempotencyTests` |
| A request fails: the key must not stay locked forever. | Failure is written in a separate unit of work, so the business rollback does not undo it. Failed or stale "processing" records can be taken over with one conditional `UPDATE`. | `SecurityRegressionTests` |
| Two transfers from the same account run in parallel. | A Redis lock per account (taken in a fixed order by account id, so two opposite transfers cannot deadlock), plus `FOR UPDATE` row locks and a version column. | `ConcurrentTransferTests` |
| PostgreSQL reports a deadlock or serialization failure. | Automatic retry with increasing delay for SQL states `40P01`, `40001` and optimistic concurrency conflicts. | `RetryTransferTests` |
| Parallel transfers bypass the daily limit (check-then-act). | The risk engine runs inside the transaction, after the sender's row lock is taken. | `RiskEngineTests` (rule logic) |
| An event is lost between commit and publish, or delivered twice. | Transactional outbox. On the consumer side, an inbox with retry and replay, plus unique `EventId` constraints so side effects are written once. | `InboxReplayFlowTests`, `InboxEventDispatcherTests` |
| CVV brute force. | 5 wrong attempts lock the card for 30 minutes (counter in Redis). CVVs are stored as BCrypt hashes and never put into any other hash. | — |
| The ledger does not match the balances. | Every money movement (deposit, withdraw, transfer, card spend, card payment, top-up) writes a ledger record with the balance after it, in the same transaction. A scheduled reconciliation job checks that each balance equals its last ledger entry and that the ledger chain adds up. | `ReconciliationTests` |
| A payment provider confirms a top-up: the webhook can be forged, replayed, delivered twice or in parallel. | HMAC-SHA256 signature over timestamp + raw body (5-minute window, constant-time compare). Each `(provider, eventId)` is stored under a unique index, the top-up row is locked with `FOR UPDATE`, and money is credited only to a pending top-up whose amount and currency match exactly. | `PaymentWebhookTests`, `PaymentWebhookSignatureTests` |

## Top-ups via a payment provider

Money is never added just because a user asks for it. The flow mirrors how licensed payment providers work:

1. The user creates a top-up request: `POST /api/app/top-up` `{ "accountId": "...", "amount": 250.00 }`. It is stored as `Pending`; the balance does not change.
2. The user pays on the provider's page (not part of this project).
3. The provider calls `POST /api/payments/webhooks/{provider}` with a signed body:

```http
X-Bank-Signature: t=1766140000,v1=<hex HMAC-SHA256(secret, "{t}.{raw body}")>

{ "eventId": "evt_123", "type": "payment.succeeded", "topUpId": "...",
  "paymentId": "pay_456", "amount": 250.00, "currency": "TRY" }
```

| Webhook | Result |
|---|---|
| Valid, amount matches, top-up pending | Account credited (transaction + ledger entry), top-up `Completed` |
| Same `eventId` again (provider retry) | `Duplicate`, nothing changes |
| Another success event for a completed top-up | `Ignored` |
| Amount or currency differs, or account closed | Top-up `NeedsReview`, nothing credited |
| `payment.failed` | Top-up `Failed` |
| Bad or missing signature, timestamp older than 5 minutes | `401`, nothing recorded |

To try it locally, create a top-up in Swagger and then simulate the provider:

```powershell
.\aspnet-core\scripts\send-test-webhook.ps1 -TopUpId <id> -Amount 250.00
```

In production each provider's secret comes from configuration (`PaymentWebhooks__Providers__<name>__Secret`); the startup guard refuses the development secret and secrets shorter than 32 characters.

## Ledger reconciliation

A background job (hourly by default, `Reconciliation:IntervalMinutes`) compares balances with the ledger on a single `REPEATABLE READ` snapshot:

- `BALANCE_MISMATCH`: an account's balance differs from the `BalanceAfter` of its latest ledger entry (the balance was changed without a ledger record).
- `LEDGER_CHAIN_BREAK`: an entry does not equal the previous entry's balance plus or minus its own amount (a ledger row was edited or one is missing).

The job only reports; it never changes data. Once staff have found the cause of a difference, they can close it with `POST /api/app/reconciliation/adjustment` (permission `Banking.Reconciliation.Adjust`):

- A reason is mandatory, and the request must state the difference and the number of chain breaks the person saw. If the account changed in the meantime the request is rejected with `409`.
- The balance and the existing ledger rows are never changed. A balance difference is closed by appending one ledger entry; chain breaks are acknowledged one by one and reported separately as `acknowledgedChainBreakCount`.
- An acknowledgement covers only the exact values that were seen, so if that row is edited again the break is reported again.
- Who closed what, when and why is listed by `GET /api/app/reconciliation/adjustments`.

Every run is stored in `AppReconciliationRuns` and exported as metrics (`ledger_reconciliation_last_issue_count`, `ledger_reconciliation_runs_total`). Staff with `Banking.Reconciliation.Run` can trigger a run with `POST /api/app/reconciliation/run` and read the latest one with `GET /api/app/reconciliation/last`. When several API instances run, a distributed lock makes sure only one of them reconciles at a time.

## Load test

`loadtest/transfers.js` is a [k6](https://k6.io) script with three scenarios: transfers spread over 20 accounts at a fixed rate, 20 concurrent users all sending from the same account (worst-case lock contention) and cached reads. About 5% of transfers are resent with the same `Idempotency-Key`. After the run it checks that the total balance of the test accounts did not change, no balance went negative and the ledger reconciliation is clean for those accounts.

It runs in GitHub Actions (**Actions → Load test → Run workflow**), where the results table appears in the job summary. Locally, with Docker:

```bash
docker compose -f docker-compose.yml -f loadtest/docker-compose.loadtest.yml up -d --build
docker run --rm --network host -v "$PWD/loadtest:/loadtest" -w / grafana/k6 run /loadtest/transfers.js
```

The override file lifts the per-user transfer rate limit, which would otherwise stop a single test user after a few requests.

### What the load test found

The first run exposed two real problems; the numbers below are from the same GitHub Actions runner (4 vCPU, API, PostgreSQL, Redis, RabbitMQ and k6 on one machine), default settings, before and after the fix:

| | Before | After |
|---|---|---|
| Successful transfers | 143 | 3,899 |
| Unexpected errors | 559 | 0 |
| Transfer throughput | 1.4 / s | 39 / s |
| Spread transfer latency p50 / p95 | 30.0 s / 33.2 s | 134 ms / 3.3 s |
| Read latency p95 | 14.9 s | 89 ms |
| Money conserved, reconciliation clean | yes | yes |

1. **Stale account after the row lock (409s).** The transfer read the accounts before taking the locks. When it then ran `SELECT ... FOR UPDATE`, EF Core returned the instance it was already tracking instead of the fresh row, so a balance changed by another transfer in the meantime was overwritten with old values and the save failed on the `RowVersion` check. The lock helper now reloads an already tracked account once the row lock is held.
2. **Connection held while waiting for a lock (stalls).** The request transaction opened before the distributed lock wait (up to 10 s), so under load the connection pool ran out and every endpoint, reads included, stopped for seconds. The transfer now does a short check without a transaction, waits for the locks, and only then opens a transaction; each retry gets a fresh transaction, which PostgreSQL requires after a deadlock.

Correctness held in both runs: even before the fix no money was created or lost, because the `RowVersion` check rejected the stale writes.


## Security hardening

These came out of a dedicated security review of the code base:

- **Permissions:** Admin-only endpoints such as event replay require an explicit permission. A default `customer` role is created for self-registered users. It has no money-creating permissions: initial balance, deposits and credit limits are staff-only.
- **Input validation:** IBAN (ISO 13616 mod-97) and Turkish national ID number are validated. IBANs and card numbers are unique across the system. Card numbers are Luhn-checked.
- **Card numbers are never stored in clear:** each card keeps an AES-256-GCM encrypted number, a keyed HMAC-SHA256 fingerprint used for lookups and uniqueness, the last four digits and a random `ctk_` token. API responses show only `**** **** **** 1234` and the token. The keys live in configuration, not in the database, so a database dump alone reveals no card numbers. Existing cards are migrated by the DbMigrator, which then clears the old column.
- **Production config guard:** Outside `Development` and `Test`, the app refuses to start with the development secrets committed to this repo (database password, encryption passphrase, RabbitMQ `guest`) or without a real signing certificate. Token requests need a registered `client_id`.
- **Sign-in:** Outside local environments the password grant (username and password sent straight to `/connect/token`) is disabled; clients sign in with authorization code + PKCE through the login page. It can be switched explicitly with `AuthServer:AllowPasswordFlow`. API endpoints answer `401`/`403` with JSON instead of redirecting to an HTML error page.
- **Dependencies:** `dotnet list package --vulnerable` reports no known vulnerabilities, and CI fails if one appears.

## Running locally

### Quick start (Docker only)

Requirements: Docker. Nothing else needs to be installed.

```bash
docker compose up -d --build
```

This builds the API and the database migrator, starts PostgreSQL, Redis and RabbitMQ, applies migrations, seeds demo data and starts the API. Open `http://localhost:8080/swagger` and sign in with `admin` / `Admin123*` (development seed data only). The RabbitMQ console is at `http://localhost:15672` (`guest` / `guest`).

The container runs in the `Development` environment and accepts plain HTTP on localhost (`AuthServer__AllowInsecureHttp`). That switch is ignored outside local environments; production still requires HTTPS and a real signing certificate (see [Production configuration](aspnet-core/README.md)).

### Running from source

Requirements: .NET 10 SDK, Docker, Node.js (for `abp install-libs`).

```bash
# 1. Start PostgreSQL (port 5434), Redis and RabbitMQ
docker compose up -d postgres redis rabbitmq

# 2. Create the database and seed demo data
cd aspnet-core/src/BankApiAbp.DbMigrator
dotnet run

# 3. Install UI libraries (used by the login page) and run the API
cd ../BankApiAbp.HttpApi.Host
abp install-libs
dotnet run
```

Open `https://localhost:44389/swagger` and sign in with `admin` / `Admin123*`.

Optional observability stack (Tempo, Prometheus, Grafana on port 3000):

```bash
docker compose -f aspnet-core/observability/docker-compose.yml up -d
```

### Tests

With PostgreSQL, Redis and RabbitMQ running (`docker compose up -d postgres redis rabbitmq`):

```bash
cd aspnet-core
dotnet test
```

The suite covers domain unit tests, EF Core tests and end-to-end HTTP integration tests that run against real PostgreSQL, Redis and RabbitMQ. The same steps run in GitHub Actions on every pull request.

## Project structure

```
aspnet-core/
├── src/
│   ├── BankApiAbp.Domain.Shared/       permissions, enums, IBAN/ID validators
│   ├── BankApiAbp.Domain/              entities (Account, Customer, cards, ledger, inbox), seeders
│   ├── BankApiAbp.Application/         BankingAppService, idempotency, risk engine, messaging
│   ├── BankApiAbp.EntityFrameworkCore/ DbContext, configurations, migrations
│   ├── BankApiAbp.HttpApi.Host/        API host, auth, rate limiting, OpenTelemetry
│   └── BankApiAbp.DbMigrator/          applies migrations and seeds data
├── test/                               unit, EF Core and HTTP integration tests
└── observability/                      OpenTelemetry Collector, Tempo, Prometheus, Grafana
```

Production configuration (environment variables, certificate) is described in [`aspnet-core/README.md`](aspnet-core/README.md).

---

## Türkçe özet

**BankApiAbp**, .NET 10 ve ABP Framework 10 ile sıfırdan geliştirilmiş bir bankacılık ve ödeme altyapısıdır: müşteri, hesap, transfer, banka kartı ve kredi kartı. Asıl odak, eşzamanlılık ve hata durumlarında doğruluktur. İstek tekrarlansa, paralel gelse ya da yarıda kesilse bile para yoktan var olmamalı, kaybolmamalı ve iki kez hareket etmemelidir.

Öne çıkanlar:
- **Idempotency:** aynı istek iki kez işlenmez.
- **Kilitler:** Redis dağıtık kilit ve PostgreSQL satır kilidi.
- **Otomatik yeniden deneme:** deadlock ve serialization hatalarında.
- **Risk motoru:** kilit altında çalışır.
- **Outbox/inbox:** event'ler kaybolmaz, tekrar teslim edilse bile tek kez işlenir.
- **Ledger:** her para hareketi için çift taraflı kayıt.
- **Mutabakat:** bakiyeler düzenli olarak ledger ile karşılaştırılır; tutarsızlık raporlanır ve metrik olarak izlenir.
- **Bakiye yükleme:** ödeme sağlayıcısının HMAC imzalı webhook'u ile; tekrar ve paralel teslimde para bir kez yazılır.
- **Güvenlik sertleştirmesi:** yetkiler, CVV deneme kilidi, IBAN ve TC doğrulaması, production yapılandırma kontrolü.
- **İzlenebilirlik:** OpenTelemetry ile uçtan uca izleme.
- **Testler:** gerçek servislerle çalışan entegrasyon testleri ve GitHub Actions ile CI.

Tek komutla çalıştırmak için Docker yeterli: `docker compose up -d --build`, ardından `http://localhost:8080/swagger` (admin / Admin123*).

Bu proje eğitim ve portföy amaçlıdır; lisanslı bir ödeme kuruluşu değildir ve gerçek parayla kullanılmamalıdır.
