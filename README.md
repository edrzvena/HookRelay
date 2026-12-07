# HookRelay

[![CI](https://github.com/edrzvena/HookRelay/actions/workflows/ci.yml/badge.svg)](https://github.com/edrzvena/HookRelay/actions/workflows/ci.yml)

HookRelay is a local webhook inspector and relay. It accepts webhooks on a stable URL and stores every request byte for byte. It answers `200` as soon as the request is safely in the database, then forwards it to your real endpoint in the background, retrying with exponential backoff until the target accepts it. A dashboard shows every request, every delivery attempt and a live countdown to the next retry, and lets you replay any event. The whole stack (SQL Server, migrations, web, worker and a fake receiver) starts with one `docker compose up`.

Built with .NET 10, ASP.NET Core MVC, EF Core on SQL Server and Hangfire, following Clean Architecture.

<!-- Demo GIF goes here once recorded: ![HookRelay demo](docs/demo.gif) -->

---

## Contents

- [Quick start](#quick-start)
- [Try the demo](#try-the-demo)
- [How it works](#how-it-works)
- [Delivery semantics](#delivery-semantics)
- [Design decisions](#design-decisions)
- [Security and supply chain](#security-and-supply-chain)
- [Limitations](#limitations)
- [Running tests](#running-tests)
- [Running without Docker](#running-without-docker)
- [Configuration reference](#configuration-reference)

---

## Quick start

Requirements: Docker (Docker Desktop or OrbStack). SQL Server runs as `linux/amd64`, so on Apple Silicon it uses emulation and its first start takes about a minute.

```bash
cp .env.example .env
# Edit .env and set MSSQL_SA_PASSWORD (8+ chars, upper/lower/digit/symbol; avoid ; ' " $)
docker compose up -d
```

| What | URL |
|---|---|
| Dashboard | http://localhost:5080 |
| Hangfire dashboard | http://localhost:5080/hangfire |
| FakeShop (demo receiver) | http://localhost:5081 |
| Health check | http://localhost:5080/health |

On startup a demo endpoint **FakeShop Payments** is created with the fixed token `demo-fakeshop-payments`, so you can send traffic right away:

```bash
docker compose run --rm simulator --count 20
```

All ports bind to `127.0.0.1` only. If port 1433 is already used by another SQL Server, set `HOOKRELAY_SQL_PORT` in `.env`.

Stop with `docker compose down` (data kept) or `docker compose down -v` (data deleted).

## Try the demo

0. **From the browser.** Open **Endpoints → Send test event** on *FakeShop Payments*, pick a template (`payment.succeeded`, `payment.failed`, `refund.created` or your own JSON) and press **Send**. You land on the event and watch it get delivered. Test events carry a **TEST** badge, and the target receives `X-HookRelay-Test: true` so it can ignore them. The steps below use the Simulator to send in bulk.

1. **Happy path.** Send five payment notifications:
   ```bash
   docker compose run --rm simulator --count 5
   ```
   Within a few seconds `/events` shows five **Delivered** events and FakeShop lists five orders.

2. **Target goes down.** Make FakeShop answer `503`, then send more:
   ```bash
   curl -X POST localhost:5081/api/mode/Down
   docker compose run --rm simulator --count 3
   ```
   The events turn **Retrying** with a countdown to the next attempt. Open one to see each attempt's status code, duration and response.

3. **Target recovers.**
   ```bash
   curl -X POST localhost:5081/api/mode/Healthy
   ```
   The waiting events become **Delivered** on their next attempt.

4. **Scale out safely.** Run three workers against the same database:
   ```bash
   docker compose up -d --scale worker=3
   docker compose run --rm simulator --count 50 --rate 20
   ```
   FakeShop's duplicate counter stays at `0`: every event is claimed by exactly one worker.

Other FakeShop modes: `Slow` (exceeds the 10 s timeout), `Flaky` (50% `500`), `RateLimited` (`429` with `Retry-After: 10`) and `Reject` (`400`, a permanent failure that is not retried). Switch modes on the FakeShop page or with `POST /api/mode/{mode}`.

Simulator options: `--url`, `--count` (default 10), `--rate` events per second (default 2), `--continuous` (until Ctrl+C). It exits with code `1` if any send failed.

## How it works

```mermaid
flowchart LR
    S[Sender<br/>e.g. Simulator] -->|POST /in/token/...| W[Web<br/>ingest + dashboard]
    W -->|store, then 200| DB[(SQL Server)]
    DB -->|claim batch<br/>UPDLOCK + READPAST| K1[Worker 1]
    DB --> K2[Worker N]
    K1 -->|forward + retry| T[Target<br/>e.g. FakeShop]
    K2 --> T
    K1 -->|attempt + new state| DB
    H[Hangfire jobs<br/>in Worker] -->|recover stuck leases<br/>delete old Delivered| DB
    W -.->|/hangfire dashboard| H
```

1. **Ingest.** `/in/{token}` and `/in/{token}/{**path}` accept every HTTP method. The request (method, sub-path, query, all headers including repeats, raw body) is committed to SQL Server first. Only then is `200 {"eventId":"..."}` returned. Unknown token gives `404`, a body over 1 MB gives `413`, and a database failure gives `503` so the sender retries from its side.
2. **Claim.** Each worker claims due events with one SQL statement (`UPDLOCK, READPAST, ROWLOCK`) and takes a 60 s lease on them. Concurrent workers skip each other's rows instead of blocking.
3. **Deliver.** The original method, body and `Content-Type` are sent to the endpoint's target URL, with the sub-path and query appended. Hop-by-hop headers, `Host` and `Content-Length` are dropped, and any incoming `X-HookRelay-*` header is stripped. HookRelay then adds `X-HookRelay-Event-Id` and `X-HookRelay-Attempt`, plus `X-HookRelay-Test: true` for events sent from the dashboard's **Send test event** form. Redirects are not followed.
4. **Record.** Every attempt is stored with status code, duration, response headers and the first 8 KB of the response body. The event's next state is written in the same transaction, guarded by lease ownership.
5. **Maintain.** Hangfire runs two recurring jobs in the worker. `recover-stuck-events` (every minute) puts events whose lease expired back to Retrying. `retention` (daily) deletes **Delivered** events older than 30 days. Failed events are never deleted automatically.

### Project layout

| Project | Role | Depends on |
|---|---|---|
| `src/HookRelay.Core` | Entities, delivery policy (classification, backoff, `Retry-After`, header rules), services, interfaces | nothing (no packages) |
| `src/HookRelay.Infrastructure` | EF Core + SQL Server, repositories, HTTP delivery client, Hangfire jobs, demo seeding | Core |
| `src/HookRelay.Web` | Ingest endpoint, MVC dashboard, Hangfire dashboard, health check | Core, Infrastructure (composition root only) |
| `src/HookRelay.Worker` | Delivery `BackgroundService` + Hangfire server | Core, Infrastructure |
| `tools/HookRelay.FakeShop` | Demo receiver with switchable failure modes and dedup | HTTP only |
| `tools/HookRelay.Simulator` | Console sender of payment-style webhooks (IDR) | HTTP only |
| `tests/HookRelay.Tests` | Unit, integration (Testcontainers SQL Server) and architecture tests | all |

The dependency rule is enforced by an architecture test, and by `HookRelay.Core` having no package or project references at all.

## Delivery semantics

- **At-least-once.** If a worker dies after the target received a request but before the result was recorded, the event is delivered again. Receivers should deduplicate on `X-HookRelay-Event-Id`. FakeShop shows how.
- **No ordering guarantee.** Events are delivered in parallel, and one retrying event never blocks the others. Use timestamps in the payload if order matters. Stripe, GitHub and Svix behave the same way.
- **Outcome classification.**
  - `2xx` counts as delivered.
  - Network errors, timeouts, `408`, `429` and `5xx` are retried.
  - Every other status (`3xx`, other `4xx`) is a permanent failure, and the event is marked **Failed** immediately.
- **Backoff.** Exponential with full jitter: `delay = random(0, min(cap, base × 2^(n−1)))`. If the target sent `Retry-After` (seconds or an HTTP date), the delay is at least that value, still capped at `cap`.

  | | base | cap | attempts per cycle |
  |---|---|---|---|
  | Default | 5 s | 1 h | 8 |
  | Docker demo profile | 2 s | 30 s | 6 |

  When a cycle's attempts are used up, the event becomes **Failed**.
- **Replay.** Any event that is not currently being delivered can be replayed from its detail page, including Delivered ones. You can also replay all Failed events of an endpoint. A replay starts a new cycle on the same event, and earlier attempts stay in the history.
- **Leases.** A claim holds the event for 60 s, longer than the 10 s HTTP timeout. A worker that loses its lease still records its attempt but cannot overwrite the event's state. If a worker crashes, the recover job releases its events.
- **Paused endpoints** keep accepting and storing webhooks, and delivery resumes when the endpoint is resumed. **Archived** endpoints stop accepting (`404`) but keep all history.

## Design decisions

- **Hangfire is not used for delivery.** Delivery needs its own state machine in queryable tables: per-event status, attempt history, countdowns, replay, lease-guarded updates and a `READPAST` claim that lets workers scale out. Wrapping each delivery in a Hangfire job would duplicate that state and hide the retries inside Hangfire's own retry logic. Hangfire does what it is good at here, which is the two recurring maintenance jobs.
- **Separate Worker host.** Delivery scales independently of the web UI (`--scale worker=3`), and the concurrent-claim guarantee can be demonstrated.
- **Atomic operations bypass the unit of work.** This is a documented deviation from the project template's repository rule. Claim, complete-with-lease-guard, release, recover, retention delete and bulk requeue run as single SQL / `ExecuteUpdate` statements in `EventRepository`, because they must be atomic under concurrency. Everything else goes through `IUnitOfWork`.
- **Sequential GUIDs, not `Guid.CreateVersion7()`.** SQL Server sorts `uniqueidentifier` by its last bytes, so EF Core's SQL Server sequential GUID generator is the one that actually avoids index fragmentation. Lists are ordered by `ReceivedAt`.
- **Polling, not SignalR.** The worker is a different process from the web app, so SignalR would need a backplane. The dashboard polls a partial view every 2 seconds instead.
- **Bodies are raw bytes.** Bodies are stored and forwarded byte for byte, so JSON, form data, gzip and binary all survive. The dashboard pretty-prints JSON and shows binary as size plus base64. All request content is rendered HTML-encoded.
- **Pure policy in Core.** Retry, backoff and classification are plain functions with injected `TimeProvider` and randomness, unit-tested without HTTP or a database.

## Security and supply chain

- **Runtime floor.** Everything that runs outside a developer machine uses .NET runtime 10.0.15: CI installs SDK 10.0.404, and container images are pinned to exact `10.0.15` tags.
- **NuGet.**
  - Central Package Management keeps all versions in `Directory.Packages.props`.
  - NuGet audit runs in `all` mode, and every advisory level fails the build.
  - CI also fails on `dotnet list package --vulnerable --include-transitive`.
  - `Newtonsoft.Json` is pinned above the version Hangfire requests, because of GHSA-5crp-9r3c-p9vr.
- **Container images.**
  - Images are Ubuntu chiseled: no shell, no package manager, running as a non-root user (UID 1654).
  - Images that talk to SQL Server use the `-extra` variant because SqlClient needs ICU.
  - CI builds all five images and scans them with Trivy, and fails on any fixable HIGH or CRITICAL vulnerability.
  - The vendor `mssql/server` image is pinned to a CU but not gated, because its OS layer carries CVEs that cannot be fixed from here.
- **CI and dependency updates.**
  - GitHub Actions are pinned to full commit SHAs.
  - The workflow has `contents: read` permission only.
  - Dependabot updates NuGet packages, Docker base images and actions weekly.
- **Secrets and HTTP.**
  - Secrets live only in `.env`, which is git-ignored, and `.env.example` documents them.
  - A strict Content Security Policy, `nosniff` and `no-referrer` are set on every response except Hangfire's own pages, which need inline scripts.
  - The dashboard uses antiforgery tokens on all forms.

## Limitations

HookRelay is built for **local use**:

- **No authentication.** Anyone who can reach the dashboard can create endpoints and replay events. The ingest URL is protected only by its random token (≥128 bits).
- **No SSRF protection.** Target URLs can point anywhere, including internal addresses.
- **Open Hangfire dashboard.** Compose sets `Hangfire:Dashboard:AllowAnonymous=true` so the demo can show it. It defaults to `false`, and then the dashboard is not mapped at all.
- **Single database.** One SQL Server instance is a single point of failure.

## Running tests

```bash
dotnet test                                              # everything (needs Docker for integration tests)
dotnet test --filter "FullyQualifiedName!~Integration"   # unit + architecture tests only
```

Integration tests start one SQL Server container through Testcontainers (the same image as `docker-compose.yml`). They cover ingest end to end through `WebApplicationFactory`, concurrent claims, lease recovery, retry until delivered against a stub server, the dashboard (including HTML-escaping of hostile payloads), maintenance jobs and demo seeding.

## Running without Docker

You need the .NET 10 SDK 10.0.403 or newer (pinned in `global.json`, rolls forward within 10.0) and a SQL Server. The easiest option is the compose database:

```bash
docker compose up -d sqlserver migrate
export ConnectionStrings__Default="Server=localhost,1433;Database=HookRelay;User Id=sa;Password=<your password>;TrustServerCertificate=True"

dotnet run --project src/HookRelay.Web          # http://localhost:5080
dotnet run --project src/HookRelay.Worker
dotnet run --project tools/HookRelay.FakeShop   # http://localhost:5081
```

Then create an endpoint in the dashboard with target `http://localhost:5081/webhooks/payments` and send to it:

```bash
dotnet run --project tools/HookRelay.Simulator -- --url http://localhost:5080/in/<token> --count 10
```

In `Development` the Hangfire dashboard is open (`appsettings.Development.json`). To apply migrations from source instead of the bundle, run `dotnet ef database update --project src/HookRelay.Infrastructure --startup-project src/HookRelay.Web`.

## Configuration reference

Configuration uses standard .NET sources (`appsettings*.json`, environment variables with `__` as the separator, command line).

| Key | Default | Docker demo | Meaning |
|---|---|---|---|
| `ConnectionStrings:Default` | none (required) | set by compose | SQL Server connection string (Web, Worker) |
| `Ingest:MaxBodyBytes` | `1048576` | | Largest accepted request body; bigger gets `413` |
| `Delivery:BaseDelaySeconds` | `5` | `2` | Backoff base |
| `Delivery:MaxDelaySeconds` | `3600` | `30` | Backoff cap (also caps `Retry-After`) |
| `Delivery:MaxAttemptsPerCycle` | `8` | `6` | Attempts before an event becomes Failed |
| `Delivery:TimeoutSeconds` | `10` | | HTTP timeout per attempt |
| `Delivery:LeaseSeconds` | `60` | | How long a claim holds an event |
| `Delivery:BatchSize` | `20` | | Events claimed per round |
| `Delivery:MaxResponseBodyBytes` | `8192` | | Response body stored per attempt |
| `Worker:PollIntervalMs` | `1000` | | Sleep when nothing is due |
| `Worker:MaxParallelism` | `8` | | Concurrent deliveries per worker |
| `Retention:DeliveredRetentionDays` | `30` | | Delivered events older than this are deleted |
| `Hangfire:Dashboard:AllowAnonymous` | `false` | `true` | Map `/hangfire` without auth (local only) |
| `Seed:DemoEndpoint:Enabled` | `false` | `true` | Create the demo endpoint on Web startup |
| `Seed:DemoEndpoint:Name` | `FakeShop Payments` | | Demo endpoint name |
| `Seed:DemoEndpoint:Token` | | `demo-fakeshop-payments` | Demo endpoint token |
| `Seed:DemoEndpoint:TargetUrl` | | `http://fakeshop:8080/webhooks/payments` | Demo endpoint target |
| `FakeShop:SlowDelaySeconds` | `15` | | Delay in `Slow` mode |
| `FakeShop:RetryAfterSeconds` | `10` | | `Retry-After` sent in `RateLimited` mode |

`.env` (compose only): `MSSQL_SA_PASSWORD` (required), `HOOKRELAY_DB` (default `HookRelay`), `HOOKRELAY_SQL_PORT` (default `1433`).
