# Topic 10: Observability and Operations

> **Topic:** What an operator can see, measure, and alert on in nShop, and what stays invisible · **Difficulty:** Intermediate · **Estimated study time:** 2 hours
> **Components:** `nShop.ServiceDefaults`, `nShop.AppDefaults`, `OutboxMetrics`/`OutboxPublisher`, relay handlers, `KafkaPullServiceWorker`, Aspire client integrations
> **Last verified:** 2026-12-14 (Batch 1 status/prerequisite clarification 2026-12-15) · **Status:** Verified for current source review and recorded harness evidence in the 2026-12-14 Phase 3 session: `tools/verification/topic-10-observability` **2/2 runtime-confirmed** (B1 frozen gauges, B2 no trace headers); the rest is static plus vendor documentation. This describes current instrumentation/gaps, not production operational readiness or learner mastery.
> **Related:** [AI cross-cutting § Observability](../ai/cross-cutting.md#observability) (summary table) · [Topic 05 §2.8](./05-transactional-outbox.md) (outbox operations) · [Topic 02](./02-reliable-event-relay.md) (parked events) · [Topic 03](./03-kafka-consumers-retry-dlq.md) (DLQ) · [Learning index](./README.md)

---

## 1. Learning objectives

1. Map the three telemetry signals (logs, metrics, traces) onto each hop of both pipelines, and find the blind spots.
2. Explain why trace context does not cross EventStoreDB and Kafka here, and what propagation would require.
3. Read the outbox metrics critically: what a gauge means, when it is refreshed, and how it misleads during failures
   (runtime-confirmed).
4. Distinguish liveness from readiness from **progress**, and explain why none of the health checks here detect a stuck
   pipeline.
5. Design SLO-style signals (lag, age of the oldest unprocessed item, terminal-state counts) for asynchronous systems.

**Mandatory prerequisites:** basic OpenTelemetry concepts (spans, context propagation, instruments).

**Recommended background:** [Topic 01](./01-projection-idempotency-ordering-consistency.md), [Topic 02](./02-reliable-event-relay.md), [Topic 03](./03-kafka-consumers-retry-dlq.md), and [Topic 05](./05-transactional-outbox.md) for the pipeline behavior and metrics discussed here.

---

## 2. Fundamental concepts

### 2.1 Telemetry wiring (Observed)

| Host | Defaults | Metrics | Tracing | Health |
| --- | --- | --- | --- | --- |
| Catalog API | `AddServiceDefaults` (`Apis/Catalog/nShop.Catalog.Api/Program.cs:5`) | ASP.NET Core, HttpClient, runtime | ASP.NET Core (gRPC server requests), HttpClient, `AddSource(ApplicationName)`; gRPC client instrumentation commented out (`nShop.ServiceDefaults/Extensions.cs:56-73`) | `self` check registered, **no endpoint mapped** (KL-26) |
| Inventory API | `AddServiceDefaults` (`Apis/Inventory/nShop.Inventory.Api/Program.cs:12`) | Same + meter `nShop.Inventory.Outbox` (`:55-56`) | Same | `/health`, `/alive` in Development only; **only `self`** (`nShop.ServiceDefaults/Extensions.cs:102-128`) |
| SyncService | `AddAppDefaults` (`Apis/Catalog/nShop.Catalog.SyncService/Program.cs:2`) | Runtime only | gRPC client, HttpClient; `AlwaysOnSampler` in Development (`nShop.AppDefaults/AppDefaultsExtensions.cs:40-55`) | No HTTP host |

Logs go to OpenTelemetry with formatted messages and scopes. Export uses OTLP only when `OTEL_EXPORTER_OTLP_ENDPOINT`
is set (`nShop.ServiceDefaults/Extensions.cs:82-95`), which the Aspire AppHost does for the projects it starts. SyncService
is not started by the AppHost (KL-18), so its telemetry does not reach the dashboard by default.

**Custom instrumentation is limited to one meter.** No `ActivitySource` exists anywhere: `AddSource(ApplicationName)`
subscribes to a source that no code creates. Grep for `ActivitySource|StartActivity` finds only that line.

**Aspire client integrations (External, not runtime-verified).** Aspire.Confluent.Kafka 8.2.2 "enables corresponding
health check, logging and metrics" (no tracing is listed; NuGet README). The Mongo, Elasticsearch, and Redis Aspire
integrations document their own tracing and health checks. Catalog API registers such health checks but never exposes
them. The Inventory Kafka producer is a bare `ProducerBuilder` (`Apis/Inventory/nShop.Inventory.Infrastructure/DependencyInjection.cs:44`),
and its EF Core context has no health check or instrumentation registered.

### 2.2 Distributed tracing stops at every asynchronous hop

```mermaid
flowchart LR
  C[gRPC client] -- traceparent over HTTP/2 --> A[Catalog API span]
  A -- no trace context in event metadata --> E[(EventStoreDB)]
  E -- relay: new root, no span at all --> K[(Kafka: headers event-type, x-event-id, x-stream-id, x-stream-revision)]
  K -- no traceparent --> S[SyncService: no consumer span]
  S --> M[(Mongo / ES / Redis client spans, if emitted, are roots)]
  I[Inventory API span] -- commits outbox row, no trace id stored --> O[(outbox_messages)]
  O -- publisher: no span --> K2[(inventory.events: no headers)]
```

- **Synchronous hops** propagate through HTTP/2 headers. HttpClient instrumentation injects W3C `traceparent` by
  default (External, OpenTelemetry .NET documentation), and gRPC .NET clients run over HttpClient.
- **Asynchronous hops do not.** The relay writes four custom headers and no trace context
  (`Apis/Catalog/nShop.Catalog.Api/Publishing/IntegrationEventRelayHandler.cs:158-168`). The outbox stores no trace ID,
  and `KafkaEventBus` writes no headers. **Runtime-confirmed (B2):** with an active, sampled `Activity`,
  `KafkaEventBus.PublishAsync` produced a message with 0 headers.
- **Consequence:** a product update cannot be followed from the API call to the read-model write in a trace viewer.
  Correlation is possible only through logs, by event ID or stream ID, which the relay and the consumer both log
  (`Apis/Catalog/nShop.Catalog.Api/Publishing/IntegrationEventRelayHandler.cs:175-177`;
  `Infrastructure/nShop.Infrastructure.KafkaPullService/KafkaPullServiceWorker.cs:123-131`).

**What propagation needs here:** (1) capture `Activity.Current` context at command time, (2) persist it **with the
event**, either in EventStoreDB event metadata (the repository writes none, `EventStoreDBRepository.cs:93-97`) or in an
outbox column, (3) inject it into Kafka headers, and (4) start consumer spans that *link* to, or are children of, the
extracted context. Step 2 is the crux: in an asynchronous pipeline the context must survive storage, not just transport.
OpenTelemetry messaging semantic conventions recommend span **links** for batch and asynchronous consumers.

### 2.3 Metrics: one well-designed meter, and its blind spot

`nShop.Inventory.Outbox` (`Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/OutboxMetrics.cs:8-35`):

| Instrument | Kind | Updated |
| --- | --- | --- |
| `inventory.outbox.publish.success` / `.failure` / `inventory.outbox.retry` / `inventory.outbox.quarantined` | Counters | Per message (`Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/OutboxPublisher.cs:51`, `:70-71`, `:107-108`, `:152`) |
| `inventory.outbox.publish.duration` (ms) | Histogram | Per publish attempt |
| `inventory.outbox.pending`, `inventory.outbox.oldest_pending_age` (s), `inventory.outbox.quarantined.count` | Observable gauges over static fields | **Only at the end of a completed `PublishBatchAsync`** (`Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/OutboxPublisher.cs:124-126`) |

**Strengths.** The design includes **oldest pending age**, which is the right SLO signal for an asynchronous queue
because it measures staleness rather than volume. Instruments carry no tags, so there is no cardinality risk.
Integration tests assert the instruments with a `MeterListener`
(`Tests/nShop.Inventory.IntegrationTests/OutboxPublisherTests.cs:780-800`; not run in the 2026-12-14 Phase 3 session because Docker was unavailable; later accepted A4 closure evidence reports the Inventory integration suite 162/162, not rerun by Batch 1).

**Blind spot (new KL-47, runtime-confirmed B1).** The gauges hold the values computed at the end of the last completed
batch. If a batch throws before line 124, for example because PostgreSQL is unreachable and the claim fails, the
background service logs, waits 5 s, and retries
(`Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/OutboxPublisherBackgroundService.cs:34-38`), and the
gauges keep reporting the old values indefinitely. The harness seeded `pending=5`, `oldest_pending_age=12 s`, ran the
production publisher against a closed port (a real `NpgsqlException`), waited 3 s, and still read 5 and 12 s. An alert
on `oldest_pending_age > N` therefore **does not fire** while the publisher cannot reach its database, and a value of
0 can mean "healthy" or "frozen at a healthy value".

**Inference:**

- The `Meter` and the gauge backing fields are `static`, so the values are process-global. Each replica reports the
  **database-wide** totals. Summing `pending` across replicas overcounts; use `max` instead.
- `publish.success` is counted before `MarkPublishedAsync`. A lease-lost publish is counted as a success even though
  the message will be published again, so the counter measures deliveries (including duplicates), not unique events.

**Missing everywhere else (KL-46):** there are no metrics for relay throughput, parked events, Kafka consumer lag,
retries, DLQ writes, projection latency, or EventStoreDB append conflicts. Kafka consumer lag is the standard
"is SyncService keeping up" signal and has to come from broker-side tooling. Parked-event counts must be read from
EventStoreDB's persistent-subscription statistics. **Unverified:** whether the Aspire Kafka producer metrics emit
anything; this depends on statistics being enabled, and no `StatisticsIntervalMs` is configured.

### 2.4 Health: liveness, readiness, and progress

| Question | What would answer it | nShop |
| --- | --- | --- |
| Is the process alive? | `/alive` (`self`) | Inventory in Development only |
| Can it serve requests? | Readiness: DB/broker connectivity | **Not implemented.** Inventory's `/health` = `self` only (KL-48) |
| Is the background pipeline making progress? | Progress: lag, last-success timestamp, oldest age | **Not implemented** for the relay or the consumer; for the outbox, the gauge in §2.3 (with its blind spot) |

**Observed failure modes no health check detects:** a relay subscription stuck in its reconnect loop
(`Apis/Catalog/nShop.Catalog.Api/Publishing/EventStorePersistentSubscriptionWorker.cs:78-82`); a consumer blocked in
`Consume()` (KL-40); the outbox looping on errors; SyncService not running at all (KL-18).

### 2.5 Logs: the actual operational backbone

Structured templates are consistent and carry correlation fields: topic, partition, offset, event type, event ID, and
stream ID. Terminal events log at Error or Critical (parking at
`Apis/Catalog/nShop.Catalog.Api/Publishing/IntegrationEventRelayHandler.cs:224-227`; quarantine at
`Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/OutboxPublisher.cs:93-100`).

**Volume (Observed; impact is Inference):** the consumer logs two Information lines per message ("Processing…" per
attempt, then "succeeded"; `Infrastructure/nShop.Infrastructure.KafkaPullService/KafkaPullServiceWorker.cs:123`,
`:188`), and the relay logs one per event (`Apis/Catalog/nShop.Catalog.Api/Publishing/IntegrationEventRelayHandler.cs:175`). At high throughput, per-message Information logging is costly and
should be sampled or demoted to Debug, with metrics carrying the rates instead.

---

## 3. Problems the concepts solve

| Problem | Tool | Here |
| --- | --- | --- |
| "Where did this request go?" | Distributed traces | Synchronous hops only |
| "Is the async pipeline behind?" | Lag/age metrics | Outbox only (with a blind spot) |
| "Did anything go terminal?" | Counters + logs on park/DLQ/quarantine | Logs everywhere; counters only for the outbox |
| "Should the orchestrator restart or route around me?" | Liveness/readiness | Development-only and dependency-blind |

## 4. Repository implementation / 5. Important source-code references

| Concern | Source |
| --- | --- |
| Web defaults | `nShop.ServiceDefaults/Extensions.cs:21-128` |
| Worker defaults | `nShop.AppDefaults/AppDefaultsExtensions.cs` |
| Outbox meter | `Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/OutboxMetrics.cs` |
| Gauge refresh point | `Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/OutboxPublisher.cs:124-126` |
| Snapshot query | `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Repositories/OutboxMessageRepository.cs:98-123` |
| Relay headers | `Apis/Catalog/nShop.Catalog.Api/Publishing/IntegrationEventRelayHandler.cs:158-168` |
| Harness | `docs/knowledge-base/tools/verification/topic-10-observability/Program.cs` |

## 6. Step-by-step flow: how the outbox gauges evolve during a database outage

```mermaid
sequenceDiagram
  participant BG as OutboxPublisherBackgroundService
  participant P as OutboxPublisher
  participant DB as PostgreSQL
  participant G as Gauges (static)
  BG->>P: PublishBatchAsync
  P->>DB: claim → ok … snapshot
  P->>G: UpdateQueueState(pending=0, age=0)
  Note over DB: outage begins
  BG->>P: PublishBatchAsync
  P->>DB: claim → NpgsqlException
  P--xBG: throws before UpdateQueueState
  BG->>BG: LogError, delay 5 s, loop
  Note over G: still pending=0, age=0 (B1 confirmed)
```

## 7. Design patterns and principles

The three pillars; the RED (rate, errors, duration) and USE methods; age-of-oldest-item as a queue SLI; health-check
separation (liveness ≠ readiness); context propagation via carriers (W3C Trace Context); span links for asynchronous
messaging.

## 8. Architectural decisions and trade-offs

| Decision | Benefit | Cost |
| --- | --- | --- |
| Aspire service defaults | Zero-effort baseline telemetry | Baseline only covers synchronous HTTP |
| Gauges backed by a DB snapshot taken per batch | Accurate, DB-wide queue state | One aggregate query per batch (KL-37); frozen on failure (KL-47) |
| Health endpoints Development-only (template default) | Avoids exposing internals | Orchestrators get no probes unless re-enabled (KL-26) |
| Logs as the correlation mechanism | Already present and structured | Manual joins; volume |

## 9. What the implementation does well

- The outbox meter chooses the right signals (oldest age, quarantined count, retries), has no cardinality risk, and is
  covered by tests.
- Log messages are structured and carry consistent correlation identifiers across relay, consumer, and outbox.
- Terminal transitions (park, DLQ, quarantine) are logged at Error or Critical with the identifiers needed for
  recovery.
- The OTLP exporter is configured by environment variable, so there is no vendor lock-in.

## 10. What could be improved

| # | Issue | Option | Confidence |
| --- | --- | --- | --- |
| 10.1 | KL-47 frozen gauges | Publish a "last successful snapshot at" timestamp gauge, or compute age at observation time from a stored `oldestCreatedAt`; alert on staleness | High (runtime-confirmed) |
| 10.2 | KL-46 no asynchronous trace propagation | Persist trace context in event metadata and an outbox column; inject `traceparent`; create consumer spans with links | High |
| 10.3 | KL-46 no pipeline metrics | Counters for relayed, parked, DLQ'd, and retried events; a projection-latency histogram (event timestamp → write) | High |
| 10.4 | KL-48 dependency-blind health | `AddNpgSql`/`AddDbContextCheck`, Kafka checks, and progress checks fed by last-success timestamps | High |
| 10.5 | KL-26 Development-only endpoints | Map health endpoints on an internal port in production | High |
| 10.6 | Per-message Information logs | Demote to Debug; rely on metrics | Medium |

## 11. Failure scenarios and edge cases

| Scenario | What the operator sees | Status |
| --- | --- | --- |
| Inventory PostgreSQL unreachable | Error logs every 5 s; gauges frozen; `/health` healthy | Runtime-confirmed (gauges); Observed (health) |
| Kafka down for Inventory | Failure and retry counters climb; `oldest_pending_age` grows | Observed |
| Relay events parked | One Error log per event; no metric | Observed |
| SyncService lagging | Nothing in nShop telemetry; broker lag only | Observed (absence) |
| SyncService not deployed | Nothing at all | Observed (KL-18) |
| A trace for a product update | Ends at the Catalog API gRPC span | Runtime-confirmed (B2, Inventory bus) + Observed (relay) |

## 12. Alternative designs

| Alternative | Gain | Cost |
| --- | --- | --- |
| OpenTelemetry Kafka instrumentation (`Confluent.Kafka.Extensions.Diagnostics` or OTel contrib) | Automatic producer and consumer spans and header injection | Still needs context persisted across EventStoreDB and the outbox |
| CDC-based outbox (Topic 05) | Lag is measured by the connector | A new operational component |
| Exporter-side derived metrics from logs | No code change | Fragile; expensive |
| Synthetic probes (write a canary, wait for it in the read model) | End-to-end freshness SLI | Test data in production stores |

## 13. Real-world engineering lessons

1. In asynchronous systems, **age of the oldest unprocessed item** beats queue length as a health signal.
2. A gauge is only as fresh as its last update. Export the update time, or alert on its absence.
3. Trace context must be **stored** with the message to survive a database hop.
4. "Healthy" must mean "making progress" for background workers, not just "process running".
5. Logs with consistent identifiers are the safety net when metrics and traces are missing; nShop has that net.

## 14. Cross-topic connections

- Topic 02: there is no metric for parked events.
- Topic 03: there are no lag or DLQ metrics.
- Topic 05: the outbox meter.
- Topic 11: the metric tests need Docker.
- Topic 12: prioritizing KL-46, KL-47, and KL-48.

## 15. Practical exercises

| # | Exercise | Location |
| --- | --- | --- |
| 1 | Run the harness and explain why B1 holds; then change your own copy to export a "last refresh" gauge | `docs/knowledge-base/tools/verification/topic-10-observability` |
| 2 | Design the EventStoreDB metadata schema for `traceparent` and the consumer-side extraction | `EventStoreDBRepository.cs:93-97`; `KafkaPullServiceWorker.cs:110-131` |
| 3 | Write PromQL-style alert rules for the outbox that survive KL-47 | `OutboxMetrics.cs` |
| 4 | Define readiness vs progress checks for the relay worker | `EventStorePersistentSubscriptionWorker.cs` |
| 5 | Estimate log volume per 1,000 product updates across relay and consumer | §2.5 |

## 16. Self-assessment questions

<details><summary>1. Why does the Catalog API trace end at the gRPC server span?</summary>No ActivitySource creates child spans, and no trace context is written to EventStoreDB metadata or Kafka headers.</details>
<details><summary>2. When does <code>inventory.outbox.oldest_pending_age</code> lie?</summary>When batches fail before the snapshot (for example, DB unreachable): it stays at the last computed value. It also does not grow between refreshes.</details>
<details><summary>3. How should you aggregate <code>inventory.outbox.pending</code> across 3 replicas?</summary>Use max (or any one replica), not sum: each replica reports the DB-wide count.</details>
<details><summary>4. Which signal detects a lagging SyncService today?</summary>None inside nShop; only broker-side consumer-group lag.</details>
<details><summary>5. Why is propagating context through the outbox harder than through HTTP?</summary>The request ends before publication; the context must be persisted with the row and restored later by another process.</details>

## 17. Further reading

- OpenTelemetry: semantic conventions for messaging spans (span links, `messaging.*` attributes)
- W3C Trace Context recommendation
- Google SRE Book: "Monitoring Distributed Systems" (the four golden signals)
- Microsoft: .NET Aspire service defaults and health checks
- Confluent: monitoring consumer lag
