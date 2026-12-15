# Engineering Learning Knowledge Base: Index

> Topic: Learning navigation · Last verified: 2026-12-15 (Batch 1 integrity/learning-path reconciliation) · Status: Verified navigation; every topic's source/test/learner status is separate (see below).
> Related: [Lộ trình học chính tiếng Việt](../vi/learning-roadmap.md) (primary Vietnamese curriculum) · [AI Knowledge Base](../ai/README.md) ("where is it?") · [PROGRESS](../PROGRESS.md)

These English documents are preserved as **evidence dossiers/deep dives**. The primary learning entry, architecture map, roadmap and exercises are in [`../vi/README.md`](../vi/README.md).

The AI knowledge base answers *where is it and how does it work*. This learning knowledge base answers *why it works
this way, how good it is, and what you can learn from it*. Each topic uses the repository as a case study and labels
every claim with one of the evidence labels below.

### Status and evidence semantics

Keep these dimensions separate; a single word such as “Verified” does not merge them:

- **Document lifecycle:** Not Started / Investigating / Drafted / Verified / Needs Update describes documentation/source
  review state only. It does **not** mean production readiness or that the learner has mastered the topic.
- **Repository/source verification:** what was read directly in current source/configuration, with cited paths/lines.
- **Test/runtime verification:** what was actually executed, with execution date/scope, or explicitly recorded as
  not executed in that session. A test that exists/asserts behavior is not an executed test.
- **Learner mastery:** not assessed by this KB. Exercises and self-assessments are formative; there are no learner
  scores or mastery claims here.
- **Decision status:** A4 decisions use Approved/Existing/Proposed/Pending/Deferred/Production blocker. Source
  implementation, proposal and approval are distinct; pending/proposed/deferred decisions are not implemented facts.

**Historical vs current evidence:** the 2026-12-14 Phase 3 records below are preserved as historical session evidence.
A later accepted A4 closure record (2026-12-15, commit `503bd05`) reports Inventory UnitTests 184/184 and
IntegrationTests 162/162 including Docker/Testcontainers; the preceding A4-4B record (commit `aeb0c340`) is historical
145/145. Those later records were not rerun by Batch 1 and do not retroactively turn every older “not run in this
session” statement into an individually verified claim.

**Authoritative decision sources:** [A4 V1 baseline](../A4-3B-3.2-V1-Baseline-and-Authorization-Principle-Contract.md)
and [A4 decision register](../A4-3B-3.3-Decision-Register.md) are authoritative for Inventory authorization decision
status within their stated scope. Preserve Pending/Proposed/Deferred statuses and Production blockers
(AD-07/AD-11/AD-14/AD-15); do not turn proposed architecture into implemented architecture.

### Evidence labels (authoritative definition)

| Label used in the documents | Classification | Meaning and limits |
| --- | --- | --- |
| **Runtime-confirmed** | Runtime Verified (harness scope) | Reproduced by an in-process harness in [`tools/verification`](../tools/verification/): production code with documented fakes for brokers, drivers, and network stores. It is **not** an integration test; it says nothing about real broker or database behavior. Record scenario/fake boundaries. |
| **Test-confirmed** | Runtime Verified (execution scope) | A repository test that was actually executed and passed; state date and scope (unit / in-process / Docker-Testcontainers / real infrastructure). It does not prove that all claims in the topic were executed. |
| **Test-asserted** (not run in the recorded session) | Static evidence about a test | A repository/Testcontainers test exists and asserts the behavior, but was **not executed** in that recorded session. Treat as strong but unexecuted evidence, not a runtime result. |
| **Observed** | Statically Verified | Read directly in source at the cited lines. |
| **External** | Vendor Documented | Authoritative vendor documentation (librdkafka, EventStoreDB/KurrentDB, PostgreSQL, Microsoft); record version/date where relevant. Not reproduced in this repository. |
| **Inference** | Inferred | Reasoned from code plus semantics; not demonstrated. |
| **Unverified** | Unverified | Insufficient evidence or runtime-dependent behavior not checked. |

No topic is fully runtime-verified by this repository: PostgreSQL locking, MongoDB, Elasticsearch, Redis, real Kafka
brokers, and EventStoreDB behavior depend on Docker/real-infrastructure suites and are not all executed in the recorded
evidence. Later accepted A4 closure results are explicitly scoped to Inventory tests and do not prove every topic claim.

Each topic follows a 16-section template (learning objectives, concepts, problems, implementation, references, flows,
patterns, decisions, strengths, improvements, failure scenarios, alternatives, lessons, exercises, self-assessment,
further reading). Topics 02/05/08 add a 17th cross-topic section; Topics 07–12 merge sections 3–5 where §2 already
covers them.

## Suggested learning path

**Mandatory prerequisites** are knowledge/sections needed before a topic. **Recommended background** improves context
but is not required first. The topic numbers are stable historical IDs; read in the order below, not numerical order.

```mermaid
flowchart LR
  T04[04 Event sourcing and CQRS] --> T06[06 Concurrency control]
  T04 --> T01[01 Projection idempotency, ordering, consistency]
  T04 --> T02[02 Reliable event relay]
  T06 --> T07[07 Idempotent APIs]
  T01 --> T05[05 Transactional outbox]
  T01 --> T02
  T05 --> T02
  T01 --> T03[03 Kafka consumers, retry, DLQ]
  T05 --> T07
  T04 --> T08[08 Architecture styles compared]
  T05 --> T08
  T01 -.-> T08
  T06 -.-> T08
  T08 -.-> T09[09 Multitenancy and security]
  T06 -.-> T09
  T07 -.-> T09
  T01 -.-> T10[10 Observability and operations]
  T02 -.-> T10
  T03 -.-> T10
  T05 -.-> T10
  T01 -.-> T11[11 Testing with real infrastructure]
  T09 -.-> T11
  T01 --> T12[12 Technical debt and trade-offs]
  T02 --> T12
  T05 --> T12
  T08 --> T12
```

**Recommended reading order:** `04 → 06 → 01 → 05 → 02 → 03 → 07 → 08 → 09 → 10 → 11 → 12`.

This order respects every declared mandatory Topic prerequisite. Solid arrows are mandatory topic dependencies; dotted
arrows are recommended background. Several prerequisites are external background knowledge rather than KB topics:
DDD basics, Kafka basics, SQL/PostgreSQL transactions, OAuth2/JWT, EF query filters, MongoDB operators, and OpenTelemetry
concepts are required by the listed topic but are not yet standalone modules in this KB.

## Topic catalog

| # | Topic | Status (document/source review; not mastery) | Difficulty | Prerequisites | Learning objectives (summary) | Repository components | Related |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 01 | [Projection idempotency, ordering, and consistency](./01-projection-idempotency-ordering-consistency.md) | **Verified (source review + in-process harness 15/15; 2026-12-14 Phase 3; real stores/Docker not run in that session)** | Advanced | Mandatory: T04 event-sourcing basics; Kafka topics/partitions/groups/offsets; C# async/`Task.WhenAll`; MongoDB update operators. Background: Kafka/EventStoreDB/MongoDB fundamentals not taught here. Recommended: T02/T03 after this topic. | Delivery semantics; idempotency classes; revision guards; checkpoints; partial failure; DLQ vs backpressure; the KL-11 dispatch defect | Projection relay, `KafkaPullServiceWorker`, SyncService handlers, `ProjectionRevisionClassifier` | 02, 03, 05, 08 |
| 02 | [Reliable event relay (EventStoreDB → Kafka)](./02-reliable-event-relay.md) | **Verified (source review + 42/42 non-Docker Catalog tests recorded 2026-12-14; real EventStoreDB test not run in that session)** | Advanced | Mandatory: T01 §2.2/2.4; T05 §2.1/2.7; T04 event-sourcing basics. Recommended: EventStoreDB/Kafka fundamentals. | Log-tailing publication vs dual write; ack/park/retry; start positions and cutover; subscription drift | `Apis/Catalog/nShop.Catalog.Api/Publishing/*`, `CATALOG-RELAY-OPERATIONS.md` | 01, 05 |
| 03 | [Kafka consumers, retry, and dead-letter handling](./03-kafka-consumers-retry-dlq.md) | **Verified (source review + 22 worker tests in 56/56 SyncService tests; harness 4/4; no real broker)** | Advanced | Mandatory: T01 §2.2/2.4/2.7; Kafka basics (topics, partitions, consumer groups, offsets); .NET `BackgroundService`. Recommended: T02. | Commit strategies, head-of-line blocking, classification, rebalancing, DLQ design and replay | `Infrastructure/nShop.Infrastructure.KafkaPullService/*` | 01 |
| 04 | [Event sourcing and CQRS in Catalog](./04-event-sourcing-and-cqrs.md) | **Verified (source review; CategoryData 4/4; KurrentDB Docker test not run in that session)** | Intermediate | Mandatory: practical .NET service experience (MediatR/gRPC/System.Text.Json), basic DDD/aggregates/invariants, C# pattern matching. Recommended: none; no prior event-sourcing assumed. | Aggregates, `Apply`/`Project`, optimistic concurrency, event naming as a persisted contract | `Aggregates/*`, `EventStoreDBRepository` | 01, 02, 08 |
| 05 | [Transactional outbox, concurrency control, and idempotency (Inventory)](./05-transactional-outbox.md) | **Verified (source review; Phase 3 PostgreSQL/Docker tests unrun in that session; later accepted A4 closure records Inventory IntegrationTests 162/162 incl. Docker/Testcontainers; Batch 1 did not rerun)** | Advanced | Mandatory: SQL transactions; basic PostgreSQL locking; Kafka producer basics; T01 §2.2–2.4. Recommended: T06. | Dual write; atomicity boundary; `SKIP LOCKED` claiming; leases and fencing; lock hierarchy and deadlock-freedom; three idempotency mechanisms; end-to-end ordering; polling vs CDC vs direct vs Kafka transactions | Inventory handlers, repositories, `OutboxPublisher`, `KafkaEventBus` | 01, 02, 06, 07 |
| 06 | [Concurrency control: optimistic vs pessimistic](./06-concurrency-control.md) | **Verified (source review; Phase 3 DB/Docker tests unrun; later accepted A4 closure records Inventory IntegrationTests 162/162 incl. Docker/Testcontainers; Batch 1 did not rerun)** | Advanced | Mandatory: T04 §2.3; basic SQL transactions. Recommended: PostgreSQL isolation/locking background; T05 is not required. | Advisory locks + `FOR UPDATE`, lock ordering, deadlock avoidance, EventStoreDB expected revision | Inventory handlers and repositories; `EventStoreDBRepository` | 05, 07 |
| 07 | [Idempotent APIs](./07-idempotent-apis.md) | **Verified (source review; Phase 3 unit tests 58/58; later accepted A4 closure records Inventory IntegrationTests 162/162 incl. Docker/Testcontainers; Batch 1 did not rerun)** | Intermediate | Mandatory: T05 §2.5; T06 §2.4. Recommended: T05/T06 completed. | Request IDs, idempotency keys, fingerprints, stored results, conflicts | `OperationRequestFingerprint`, Inventory handlers | 06 |
| 08 | [Architecture styles compared (ES/CQRS vs Clean Architecture)](./08-architecture-styles-compared.md) | **Verified (static csproj/source review)** | Advanced | Mandatory: T04; T05. Recommended: T01; T06. | Matching a style to the domain; coupling; testability | Both bounded contexts | all |
| 09 | [Multitenancy and security](./09-multitenancy-and-security.md) | **Verified (source review + latest accepted A4 closure evidence 184/184 unit, 162/162 integration; historical A4-4B 145/145; Production auth blocked; Batch 1 not rerun)** | Intermediate | Mandatory: basic OAuth2/JWT knowledge; EF Core query filters. Recommended: T06, T07, T08. | Tenant from claims, EF query filters, write validation, A4-4B operation permissions, Production blockers, missing Catalog auth | Inventory API/Authorization/DbContext; Catalog API | 08 |
| 10 | [Observability and operations](./10-observability-and-operations.md) | **Verified (source review + in-process harness B1–B2 2/2; current wiring, not production readiness)** | Intermediate | Mandatory: basic OpenTelemetry concepts (spans, context propagation, instruments). Recommended: T01, T02, T03, T05. | OpenTelemetry defaults, custom meters, missing trace propagation, health endpoints | `nShop.ServiceDefaults`, `nShop.AppDefaults`, `OutboxMetrics` | 12 |
| 11 | [Testing with real infrastructure](./11-testing-with-real-infrastructure.md) | **Verified (test inventory/source review; historical 2026-12-14 non-Docker 188 recorded; latest accepted A4 closure 184/162 recorded; Docker not rerun by Batch 1)** | Intermediate | Mandatory: none formal beyond practical .NET/xUnit/test familiarity. Recommended: T01; T09; Docker/Testcontainers background. | Testcontainers, fakes via `DispatchProxy`, tests that pass for the wrong reason | `Tests/*` | 01, 12 |
| 12 | [Technical debt and trade-offs](./12-technical-debt-and-trade-offs.md) | **Verified (synthesis; KL evidence levels preserved; not learner mastery)** | Expert | Mandatory: T01, T02, T05, T08. Recommended: T03, T04, T06, T07, T09, T10, T11. | Prioritizing KL-xx by impact and cost | `ai/known-limitations.md` | all |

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
