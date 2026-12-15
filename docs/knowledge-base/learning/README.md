# Engineering Learning Knowledge Base: Index

> Topic: Learning navigation · Last verified: 2026-12-14 · Status: Verified. All 12 topics are complete.
> Related: [AI Knowledge Base](../ai/README.md) ("where is it?") · [PROGRESS](../PROGRESS.md)

The AI knowledge base answers *where is it and how does it work*. This learning knowledge base answers *why it works
this way, how good it is, and what you can learn from it*. Each topic uses the repository as a case study and labels
every claim with one of the evidence labels below.

### Evidence labels (authoritative definition)

| Label used in the documents | Phase 4 classification | Meaning and limits |
| --- | --- | --- |
| **Runtime-confirmed** | Runtime Verified | Reproduced by an in-process harness in [`tools/verification`](../tools/verification/): production code with fakes for brokers, drivers, and network stores. It is **not** an integration test; it says nothing about real broker or database behavior. |
| **Test-confirmed** | Runtime Verified | A repository test that was actually executed and passed here (non-Docker suites only, 2026-12-14). |
| **Test-asserted** (Docker, not run) | Statically Verified | A Testcontainers test asserts the behavior, but it was **not executed** (Docker was unavailable). Evidence about the test, not a runtime result. |
| **Observed** | Statically Verified | Read directly in source at the cited lines. |
| **External** | Vendor Documented | Authoritative vendor documentation (librdkafka, EventStoreDB/KurrentDB, PostgreSQL, Microsoft). Not reproduced in this repository. |
| **Inference** | Inferred | Reasoned from code plus semantics; not demonstrated. |
| **Unverified** | Unverified | Insufficient evidence. |

No topic is fully runtime-verified: PostgreSQL locking, MongoDB, Elasticsearch, Redis, real Kafka brokers, and
EventStoreDB behavior all still depend on Docker suites that have not been run (see [PROGRESS](../PROGRESS.md#prioritized-backlog)).

Each topic follows a 16-section template: learning objectives, concepts, problems, implementation, references, flows,
patterns, decisions, strengths, improvements, failure scenarios, alternatives, lessons, exercises, self-assessment, and
further reading.

## Suggested learning path

```mermaid
flowchart LR
  T04[04 Event sourcing and CQRS] --> T02[02 Reliable event relay]
  T04 --> T06[06 Concurrency control]
  T06 --> T07[07 Idempotent APIs]
  T07 --> T05[05 Transactional outbox]
  T02 --> T01[01 Projection idempotency, ordering, consistency]
  T03[03 Kafka consumers, retry, DLQ] --> T01
  T05 --> T08[08 Architecture styles compared]
  T01 --> T08
  T08 --> T09[09 Multitenancy and security]
  T08 --> T12[12 Technical debt and trade-offs]
  T10[10 Observability and operations] --> T12
  T11[11 Testing with real infrastructure] --> T12
```

**Recommended reading order:** 04 → 06 → 07 → 05 → 02 → 03 → 01 → 08 → 09 → 10 → 11 → 12. Start with the write-side
foundations, move to reliable publication, then the consumer side, and finish with the cross-cutting synthesis. The
topic numbers keep the original roadmap. The documents were written in the order 01, 05, 02, 03, 04, 06, 07, 09, 10,
11, 08, 12, so earlier-written topics sometimes forward-reference later ones.

In Topics 07–12, template sections 3–5 (problems, implementation, references) are merged into one heading where §2
already covers them, to avoid duplicating content.

## Topic catalog

| # | Topic | Status | Difficulty | Prerequisites | Learning objectives (summary) | Repository components | Related |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 01 | [Projection idempotency, ordering, and consistency](./01-projection-idempotency-ordering-consistency.md) | **Verified** | Advanced | Kafka basics; event-sourcing basics; `Task.WhenAll` | Delivery semantics; idempotency classes; revision guards; checkpoints; partial failure; DLQ vs backpressure; the KL-11 dispatch defect | Projection relay, `KafkaPullServiceWorker`, SyncService handlers, `ProjectionRevisionClassifier` | 02, 03, 05, 08 |
| 02 | [Reliable event relay (EventStoreDB → Kafka)](./02-reliable-event-relay.md) | **Verified** | Advanced | 01 §2.2 | Log-tailing publication vs dual write; ack/park/retry; start positions and cutover; subscription drift | `Apis/Catalog/nShop.Catalog.Api/Publishing/*`, `CATALOG-RELAY-OPERATIONS.md` | 01, 05 |
| 03 | [Kafka consumers, retry, and dead-letter handling](./03-kafka-consumers-retry-dlq.md) | **Verified** | Advanced | Kafka basics | Commit strategies, head-of-line blocking, classification, rebalancing, DLQ design and replay | `Infrastructure/nShop.Infrastructure.KafkaPullService/*` | 01 |
| 04 | [Event sourcing and CQRS in Catalog](./04-event-sourcing-and-cqrs.md) | **Verified** | Intermediate | — | Aggregates, `Apply`/`Project`, optimistic concurrency, event naming as a persisted contract | `Aggregates/*`, `EventStoreDBRepository` | 01, 02, 08 |
| 05 | [Transactional outbox, concurrency control, and idempotency (Inventory)](./05-transactional-outbox.md) | **Verified** (PostgreSQL behavior is Test-asserted with Docker, not run) | Advanced | SQL transactions; 01 §2.2–2.4 | Dual write; atomicity boundary; `SKIP LOCKED` claiming; leases and fencing; lock hierarchy and deadlock-freedom; three idempotency mechanisms; end-to-end ordering; polling vs CDC vs direct vs Kafka transactions | Inventory handlers, repositories, `OutboxPublisher`, `KafkaEventBus` | 01, 02, 06, 07 |
| 06 | [Concurrency control: optimistic vs pessimistic](./06-concurrency-control.md) | **Verified** (DB behavior Test-asserted with Docker, not run) | Advanced | SQL transactions | Advisory locks + `FOR UPDATE`, lock ordering, deadlock avoidance, EventStoreDB expected revision | Inventory handlers and repositories; `EventStoreDBRepository` | 05, 07 |
| 07 | [Idempotent APIs](./07-idempotent-apis.md) | **Verified** | Intermediate | — | Request IDs, idempotency keys, fingerprints, stored results, conflicts | `OperationRequestFingerprint`, Inventory handlers | 06 |
| 08 | [Architecture styles compared (ES/CQRS vs Clean Architecture)](./08-architecture-styles-compared.md) | **Verified** | Advanced | 01, 04, 05 | Matching a style to the domain; coupling; testability | Both bounded contexts | all |
| 09 | [Multitenancy and security](./09-multitenancy-and-security.md) | **Verified** (A4-4B tests run: UnitTests 184/184, IntegrationTests 145/145) | Intermediate | — | Tenant from claims, EF query filters, write validation, A4-4B operation permissions, Production blockers, missing Catalog auth | Inventory API/Authorization/DbContext; Catalog API | 08 |
| 10 | [Observability and operations](./10-observability-and-operations.md) | **Verified** (harness B1–B2 runtime-confirmed) | Intermediate | — | OpenTelemetry defaults, custom meters, missing trace propagation, health endpoints | `nShop.ServiceDefaults`, `nShop.AppDefaults`, `OutboxMetrics` | 12 |
| 11 | [Testing with real infrastructure](./11-testing-with-real-infrastructure.md) | **Verified** (188 non-Docker executions run) | Intermediate | — | Testcontainers, fakes via `DispatchProxy`, tests that pass for the wrong reason | `Tests/*` | 01, 12 |
| 12 | [Technical debt and trade-offs](./12-technical-debt-and-trade-offs.md) | **Verified** (synthesis) | Expert | most of the above | Prioritizing KL-xx by impact and cost | `ai/known-limitations.md` | all |

## Concept → repository

Use this table to find where in the repository a concept is demonstrated. "T01 §x" means Topic 01, section x.

| Concept | Where it is demonstrated | Explained in |
| --- | --- | --- |
| At-least-once delivery | Relay ack after produce; consumer commit after handlers; outbox | T01 §2.2; T05 §2.7 |
| Exactly-once / effectively-once | Absent; root creation approximates it | T01 §2.2, §12 C |
| Idempotent receiver | MongoDB root creation (`ProjectionRootCreationClassifier`) | T01 §6.1 |
| Idempotency classes (set / union / relative / insert) | MongoDB projector operators | T01 §2.3, §6.3 |
| Per-key ordering, partitioning | Kafka key = stream ID | T01 §2.4 |
| Read-side optimistic concurrency (revision guard) | `ProjectionRevisionClassifier` (wired for creation only) | T01 §2.5, §10.2 |
| Checkpoints and their atomicity | EventStoreDB checkpoint, Kafka offset, `ProjectionRevision` | T01 §2.6 |
| Retry, backoff, head-of-line blocking | `KafkaPullServiceWorker` retry loop | T01 §2.7; T03 §2.3–2.4 |
| Consumer offsets, commit placement, `auto.offset.reset` | `KafkaPullServiceWorker` | T03 §2.1–2.2 |
| Rebalancing and `max.poll.interval.ms` | (absence of handlers) | T03 §2.5 |
| Type whitelisting before deserialization | `GetEventType` + `IsSupportedEventType` | T03 §2.6 |
| Blocking calls in `BackgroundService` | Worker startup | T03 §2.7 (KL-40) |
| Dead Letter Channel | `catalog-projection-dlq` envelope | T01 §6.4 |
| Poison message vs dependency outage | `CatalogProjectionFailureClassifier` + retry policy | T01 §2.7, §10.6 |
| Partial failure across sinks | `TaskWhenAllPublisher` fan-out | T01 §2.8, §10.3 |
| Exception masking with `Task.WhenAll` | Handler order Cache → Elasticsearch → MongoDB | T01 §10.5 |
| Eventual consistency, read-your-writes | Catalog write → read path | T01 §2.9 |
| Projection rebuild and replay | Relay start positions, consumer groups | T01 §2.10, §12 F; T02 §6.2 |
| Transaction-log tailing; event store as outbox | Catalog relay | T02 §2.1 |
| Five Kafka guarantees (ack durability, idempotent produce, ordering, processing, end-to-end) | Relay producer | T02 §2.3 |
| Timeout alignment between pipeline stages | EventStoreDB `messageTimeout` vs librdkafka `message.timeout.ms` | T02 §2.7 (KL-39) |
| Ownership classification on a shared log | Relay classifier | T02 §2.8 |
| Inheritance hazards in message types (LSP) | `ProductUpdatedEvent : ProductCreatedEvent` | T01 §7, §10.1 |
| Cache write-through vs invalidation | `CacheSyncNotificationHandler` | T01 §10.8 |
| Dual-write problem; transactional outbox | Inventory handlers + `outbox_messages` | T05 §2.1–2.2 |
| `SKIP LOCKED` claiming; leases as fencing tokens | `OutboxMessageRepository` | T05 §2.3, §10.4 |
| Duplicate windows of a polling publisher | `OutboxPublisher` | T05 §2.7 |
| Polling vs CDC vs direct publish vs Kafka transactions | (design comparison) | T05 §12 |
| Event-store relay vs table outbox | Catalog relay vs Inventory outbox | T05 §13.1 |
| Partition-key choice (entity vs type) | `KafkaEventBus` vs `ProjectionEventRelayHandler` | T05 §2.6, §10.1; T01 §2.4 |
| Poison vs outage (attempt vs time budgets) | Outbox quarantine; Kafka consumer DLQ | T05 §10.5; T01 §10.6 |
| Retention of operational tables | Outbox and idempotency tables | T05 §10.6 |
| Pessimistic locking, advisory locks, lock ordering, READ COMMITTED re-read | Inventory handlers and repositories | T05 §2.4; T06 §2.4 |
| Optimistic concurrency via expected stream revision | `EventStoreDBRepository` | T04 §2.3; T06 §2.3 |
| Concurrency map across all layers | (whole repository) | T06 §2.1 |
| Event-sourced aggregate, fold, Apply/Project | `Product`, `Category` | T04 §2.1 |
| Event schema as a persisted contract; upcasting | Event type mapper; `NormalizeLegacyParentId` | T04 §2.2, §2.5 |
| Tolerant reader vs fail-fast on unknown events | `EventStoreDBRepository.FindAsync` vs relay | T04 §2.6 (KL-41) |
| Idempotency keys, fingerprints, natural keys, retry safety of RPCs | Inventory handlers; Catalog command handlers | T07 §2.2–2.4 (KL-43) |
| Tenant from claims, EF global query filters, write validation, operation authorization, defense in depth | `HttpInventoryTenantContext`, `HttpInventoryActorContext`, `AuthorizationBehavior`, `InventoryDbContext` | T09 §2.2, §2.5 |
| Secure-by-configuration startup checks; environment/authority policy; development weakenings | Inventory `Program.cs`; `InventoryAuthorizationStartupValidator`; AppHost; Aspire EventStoreDB resource | T09 §2.3 |
| Exact operation permissions and fail-closed grants | `InventoryRequestAuthorizationMap`, `InventoryAuthorizer`, `DevelopmentPermissionResolver` / test resolver | T09 §2.5 |
| Credential-neutral service client vs explicit per-call auth | `InventoryClientRegistrationExtensions` | T09 §2.6 |
| Trace context propagation across async hops (missing) | Relay headers; `KafkaEventBus`; outbox | T10 §2.2 (KL-46) |
| Queue SLIs: oldest-item age, gauge freshness | `OutboxMetrics`, `OutboxPublisher` | T10 §2.3 (KL-47) |
| Liveness vs readiness vs progress | `nShop.ServiceDefaults` | T10 §2.4 (KL-48) |
| Failure injection with DB triggers; start-gated concurrency tests | Inventory integration tests | T11 §2.3–2.4 |
| Fake vs real dependency boundary; `DispatchProxy` fakes | All test projects | T11 §2.2, §2.5 |
| Verification harness vs test | `docs/knowledge-base/tools/verification` | T11 §2.9 |
| Architecture fit per bounded context; dependency rule; shared kernel; vertical slices | Both contexts; `nShop.Core` | T08 §2.1–2.3 |
| Debt classification, interest rate, fix dependencies, fitness functions | `ai/known-limitations.md` | T12 §2.1–2.4 |
| Idempotency keys, fingerprints, natural keys, state-machine guards | Inventory handlers | T07 §2.2–2.4 (authoritative); T05 §2.5 (outbox view) |

## Repository → concept

Use this table to find which concepts a component demonstrates.

| Component / workflow | Concepts it demonstrates | Topic(s) |
| --- | --- | --- |
| `Apis/Catalog/nShop.Catalog.Api/Publishing/ProjectionEventRelayHandler.cs` | At-least-once, ack-after-produce, key-based ordering, metadata propagation | 01, 02 |
| `Apis/Catalog/nShop.Catalog.Api/Publishing/EventStorePersistentSubscriptionWorker.cs` | Server-side checkpoints, retry/park, ordering caveats | 01, 02 |
| `Infrastructure/nShop.Infrastructure.KafkaPullService/KafkaPullServiceWorker.cs` | Manual commit, inline retry, DLQ, head-of-line blocking, classification | 01, 03 |
| `Apis/Catalog/nShop.Catalog.SyncService/Program.cs` (MediatR `TaskWhenAllPublisher`) | Fan-out, shared fate, exception masking | 01 |
| `Apis/Catalog/nShop.Catalog.SyncService.MongoDb/MongoDbReadModelSyncEventHandler.cs` | Idempotent operators, root-creation idempotency, missing revision guards, KL-11 | 01 |
| `nShop.Core/ProjectionRevisionClassifier.cs` | A version-vector-style state machine for projections | 01 |
| `Apis/Catalog/nShop.Catalog.SyncService/Handlers/ElasticsearchSyncNotificationHandler.cs` | Last-writer-wins indexing; external versioning as an alternative | 01 |
| `Apis/Catalog/nShop.Catalog.SyncService/Handlers/CacheSyncNotificationHandler.cs` | Write-through vs invalidate; lossy cache entries | 01 |
| `Apis/Catalog/nShop.Catalog.Abstractions/DomainEvents/*` | Events as persisted contracts; inheritance hazards | 01, 04 |
| `Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/*` | Polling publisher, leases, fencing, quarantine, backoff, outbox metrics | 05 |
| `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Repositories/*` | `SKIP LOCKED`, `FOR UPDATE`, advisory locks | 05, 06 |
| `Infrastructure/nShop.Infrastructure.EventBus.Kafka/KafkaEventBus.cs` | Partition key semantics, delivery confirmation, swallowed batch errors | 05 |
| `Apis/Inventory/nShop.Inventory.Application/Handlers/*` | Atomicity boundary, lock hierarchy, idempotency mechanisms | 05, 06, 07 |
| `Infrastructure/EventStore/nShop.Infrastructure.EventStore.EventStoreDB/EventStoreDBRepository.cs` | Fold/rehydrate, optimistic append, tolerant vs strict reader | 04, 06 |
| `Apis/Catalog/nShop.Catalog.Abstractions/Aggregates/*` | Event-sourced aggregates, Apply/raise, invariants in Apply, retry safety | 04, 07 |
| `Apis/Catalog/nShop.Catalog.Api/Handlers/Commands/*` | Vertical slices, server-generated IDs (not retry-safe), missing reference validation | 07, 08, 09 |
| `Apis/Inventory/nShop.Inventory.Application/OperationRequestFingerprint.cs` | Canonical request fingerprints for idempotency keys | 07 |
| `Apis/Inventory/nShop.Inventory.Api/Program.cs`, `Tenancy/HttpInventoryTenantContext.cs`, `Tenancy/HttpInventoryActorContext.cs` | JWT validation, secure-by-configuration, claim-based tenancy, actor identity | 09 |
| `Apis/Inventory/nShop.Inventory.Application/Authorization/*` | Operation permissions, grant resolution, fail-closed authorization behavior | 09 |
| `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/InventoryDbContext.cs` | Global query filters, write validation, defense in depth | 09 |
| `Apis/Inventory/nShop.Inventory.Client/InventoryClientRegistrationExtensions.cs` | Credential-neutral client; explicit per-call auth | 09 |
| `nShop.ServiceDefaults/Extensions.cs`, `nShop.AppDefaults/AppDefaultsExtensions.cs` | OpenTelemetry baseline, health endpoints, exporters | 10 |
| `Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/OutboxMetrics.cs` | Queue SLIs, gauge freshness | 10 |
| `Tests/nShop.Inventory.IntegrationTests/*` | Testcontainers, trigger-based failure injection, start-gated concurrency, in-process hosts | 11 |
| `*.csproj` reference graph; `nShop.Core` | Dependency rule, shared kernel, bounded contexts | 08 |
| `docs/knowledge-base/ai/known-limitations.md` | Debt classification and prioritization | 12 |

## Verification tooling

| Tool | Purpose | How to run |
| --- | --- | --- |
| [`tools/validate-kb.js`](../tools/validate-kb.js) | Checks every Markdown link and anchor, and every `path:line` citation, in `docs/knowledge-base` and `.github` | `node docs/knowledge-base/tools/validate-kb.js` (add `show` to print the cited lines) |
| [`tools/verification/topic-01-projection`](../tools/verification/topic-01-projection/Program.cs) | Runs the Topic 01 runtime scenarios S1–S8 against production code, without Docker | `dotnet restore --configfile nuget.config; dotnet run --no-restore` in that folder |
| [`tools/verification/topic-03-consumer`](../tools/verification/topic-03-consumer/Program.cs) | Topic 03 scenarios C1–C2 (startup blocking, effective consumer config) | `dotnet restore --configfile nuget.config; dotnet run --no-restore` in that folder |
| [`tools/verification/topic-05-outbox`](../tools/verification/topic-05-outbox/Program.cs) | Topic 05 scenarios O1–O6 (Kafka key and headers, delivery confirmation, serialization round-trip, poison types, producer defaults). It does **not** simulate PostgreSQL. | `dotnet restore --configfile nuget.config; dotnet run --no-restore` in that folder |
| [`tools/verification/topic-10-observability`](../tools/verification/topic-10-observability/Program.cs) | Topic 10 scenarios B1–B2: outbox gauges freeze when the claim fails against an unreachable PostgreSQL (a real connection failure, not a simulation), and no trace headers reach Kafka. | `dotnet restore --configfile nuget.config; dotnet run --no-restore` in that folder |
