# Knowledge Base Progress

> Topic: Progress tracker · Last updated: 2026-12-15 (Mission KB & Learning Roadmap; Batch 1 remediation preserved) · Current phase: **Phase 3 complete (learning topics Verified statically/test-recorded); Phase 4 Not Started**
>
> **Vietnamese primary learning track (2026-12-15):** Start at [`vi/README.md`](./vi/README.md) · Architecture map: [`vi/architecture-learning-map.md`](./vi/architecture-learning-map.md) · Roadmap: [`vi/learning-roadmap.md`](./vi/learning-roadmap.md) · Mastery tracker: [`vi/progress-and-mastery.md`](./vi/progress-and-mastery.md) · AI tutor: [`vi/ai-tutor-guide.md`](./vi/ai-tutor-guide.md) · Maintenance/validation: [`vi/maintenance-and-validation.md`](./vi/maintenance-and-validation.md). English `learning/` and `ai/` documents are preserved as evidence dossiers/operational reference. The historical English status/validation records below are retained; no tests/builds were rerun by this KB mission.
> Related: [README.md](./README.md), [ai/README.md](./ai/README.md), [learning/README.md](./learning/README.md), [RECONNAISSANCE.md](./RECONNAISSANCE.md)

Statuses: Not Started · Investigating · Drafted · Verified · Needs Update

**A4-4B maintenance update (2026-12-15):** Security docs reconciled with Inventory operation-level authorization
(commit `aeb0c340`). Inventory UnitTests 184/184 and IntegrationTests 145/145 passed. KL-45 is resolved for
Development/IntegrationTest scope; `nShop.Security.Abstractions` is wired into Inventory authorization; the client is
credential-neutral. Production authorization remains blocked by AD-07/AD-11/AD-14/AD-15; AD-10/AD-12/AD-13 are
deferred capabilities/workflow limitations. Historical Phase 3 findings below are retained as history.

**A4 closure documentation cleanup (2026-12-15):** A4 is closed at intended implementation scope with **PASS WITH FOLLOW-UPS**; no additional implementation is mandatory for closure. Latest accepted verification after tenant-claim uniqueness hardening (commit `503bd05`): Inventory UnitTests 184/184 and IntegrationTests 162/162; the A4-4B 145/145 result remains historical. That closure evidence was recorded by A4 and was not rerun by this documentation cleanup or by Batch 1. Decision statuses D-01–D-22 are unchanged: D-22 remains Pending, D-14/D-21 remain Proposed principles, D-03 remains model-neutral/Pending, and AD-07/AD-11/AD-14/AD-15 remain Production blockers. See the V1 baseline's [Unresolved Items and Future Follow-ups](./A4-3B-3.2-V1-Baseline-and-Authorization-Principle-Contract.md#unresolved-items-and-future-follow-ups) and the [canonical decision register](./A4-3B-3.3-Decision-Register.md).

**Batch 1 Knowledge Integrity & Learning Path remediation (2026-12-15):** Learning navigation/evidence semantics,
prerequisites, technical corrections, historical-vs-current test notes, and AI maintenance guidance were reconciled in
Batch 1. Batch 1 executed no builds, tests, containers, or harnesses. Phase 4 remains **Not Started**; the historical
Phase 3 verification below is retained as a snapshot rather than overwritten.

## Phase status

| Phase | Status | Notes |
| --- | --- | --- |
| 1. Reconnaissance | Verified (with corrections) | [RECONNAISSANCE.md](./RECONNAISSANCE.md) is kept as a historical snapshot |
| 2. AI KB foundation | Verified | Accepted as the baseline. Phase 3 corrections are listed below. |
| 3. Deep investigation / Learning KB | **Verified** | All 12 topics are Verified ([learning index](./learning/README.md)); Batch 1 reconciled navigation/status/prerequisites/technical corrections without rerunning tests. Historical 2026-12-14 Phase 3 Docker-dependent claims remain Test-asserted for that session; later accepted A4 closure evidence (2026-12-15) is recorded separately. |
| 4. Cross-cutting analysis | Not Started | No Phase 4 work is claimed; legacy `Phase 4 reviewed` labels were removed in Batch 1. |
| 5. Validation | Ongoing per topic | Tooling: `tools/validate-kb.js`, plus per-topic runtime harnesses |
| 6. Maintenance workflow | Partially done | [ai/change-impact-guide.md](./ai/change-impact-guide.md) now lists the learning docs and harness re-runs. `MAINTENANCE.md` is still pending. |

## Learning topics

**Evidence note:** verification-level text below records the historical 2026-12-14 Phase 3 session unless a row
explicitly cites the later accepted A4 closure record (2026-12-15, commit `503bd05`: Inventory UnitTests 184/184 and
IntegrationTests 162/162 including Docker/Testcontainers; historical A4-4B run 145/145). Batch 1 did not rerun tests.
Current reading order/prerequisites are in the [learning index](./learning/README.md).

| # | Topic | Status | Verification level |
| --- | --- | --- | --- |
| 01 | [Projection idempotency, ordering, and consistency](./learning/01-projection-idempotency-ordering-consistency.md) | **Verified** | Static trace of the full pipeline; 56/56 SyncService tests run; in-process runtime harness 15/15 scenarios; vendor docs consulted for EventStoreDB. Not exercised: a real MongoDB, Elasticsearch, Redis, Kafka, or EventStoreDB (no Docker). |
| 05 | [Transactional outbox, concurrency control, and idempotency](./learning/05-transactional-outbox.md) | **Verified** | Static trace of all 9 handlers, the repositories, the publisher, and the Kafka bus; 58/58 Inventory unit tests run; harness 7/7 (Kafka key and headers, delivery confirmation, serialization round-trip, poison types, producer defaults with librdkafka 2.15.0 loaded); librdkafka 2.15.0 docs consulted. **Not executed:** PostgreSQL locking, `SKIP LOCKED`, leases, and fencing. These are Test-asserted by the Docker suites, which were read but not run. |
| 02 | [Reliable event relay](./learning/02-reliable-event-relay.md) | **Verified** | Static trace of `Publishing/*`; 42/42 non-Docker Catalog tests run (14 relay handler tests, 5 options tests); EventStoreDB server and client docs + librdkafka docs consulted. **Not executed:** a real EventStoreDB (the KurrentDB 25.1 test needs Docker). New KL-39; KL-17 refined. |
| 03 | [Kafka consumers, retry, DLQ](./learning/03-kafka-consumers-retry-dlq.md) | **Verified** | Static; 22 worker tests (in 56/56); harness 4/4 (KL-40 runtime-confirmed); librdkafka consumer defaults consulted. Rebalance behavior is Inference (no broker). |
| 04 | [Event sourcing and CQRS](./learning/04-event-sourcing-and-cqrs.md) | **Verified** | Static; `CategoryDataIntegrityTests` 4/4; `EventStoreDBTests` read, not run (Docker). New KL-41 and KL-42. |
| 06 | [Concurrency control](./learning/06-concurrency-control.md) | **Verified** | Static synthesis; grep confirms there are no lock or statement timeouts, concurrency tokens, or deadlines. DB behavior is Test-asserted (Docker, not run). |
| 07 | [Idempotent APIs](./learning/07-idempotent-apis.md) | **Verified** | Static; Inventory unit tests 58/58, including the fingerprint tests; the concurrent duplicate tests are Test-asserted (Docker, not run). New KL-43. |
| 09 | [Multitenancy and security](./learning/09-multitenancy-and-security.md) | **Verified** | Static; `nShop.Security.Abstractions.Tests` 28/28 run (2026-12-14 historical); Inventory tenant tests Test-asserted in that session (Docker not run). Later accepted A4 closure (2026-12-15, commit `503bd05`): UnitTests 184/184, IntegrationTests 162/162; historical A4-4B 145/145 (all not rerun by Batch 1). New KL-44 and KL-45; KL-03 extended (search; citation corrected from `:17` to `:18`); Production authorization remains blocked. |
| 10 | [Observability and operations](./learning/10-observability-and-operations.md) | **Verified** | Harness `topic-10-observability` 2/2 runtime-confirmed (B1 frozen gauges with a real `NpgsqlException`; B2 no `traceparent`). Aspire Kafka 8.2.2 README consulted. New KL-46, KL-47, KL-48. |
| 11 | [Testing with real infrastructure](./learning/11-testing-with-real-infrastructure.md) | **Verified** | Historical 2026-12-14 Phase 3: all non-Docker suites run, 188 executions passing; Docker suites inspected but not run. Later accepted A4 closure (2026-12-15, commit `503bd05`): Inventory UnitTests 184/184, IntegrationTests 162/162 including Docker/Testcontainers; Batch 1 not rerun. Current source inventory: Inventory Unit 154 attrs/184 cases, Integration 142/162; Catalog Sync 47/56, Catalog Integration 40/53. Correction: `Testcontainers.Kafka` is unused, so there are no real-broker tests (AI build-test-run and RECONNAISSANCE updated). |
| 08 | [Architecture styles compared](./learning/08-architecture-styles-compared.md) | **Verified** | Static: csproj references and folder structure. Findings: `Inventory.Domain` has zero dependencies; the Catalog domain references MediatR/AutoMapper/FluentValidation and holds integration events, an ES document, and DTOs; the `INotification` marker is unused; all high-severity KLs are in the Catalog projection path. |
| 12 | [Technical debt and trade-offs](./learning/12-technical-debt-and-trade-offs.md) | **Verified** | Synthesis of KL-01…KL-48 using each entry's `Basis` column; effort sizes are Inference. Classifies defects, latent defects, risks, trade-offs, and scope; orders fixes by dependency. |

**Resume pointer:** Phase 3 is complete; historical generation order was 01, 05, 02, 03, 04, 06, 07, 09, 10, 11, 08,
12, while the reconciled learning order is in the [learning index](./README.md). Phase 4 is Not Started. Next work is
in the [prioritized backlog](#prioritized-backlog).

## Verified findings (Phase 3, Topics 02–12)

| Topic | Finding | Verification |
| --- | --- | --- |
| 02 | KL-39 (new): the 30 s subscription `messageTimeout` is shorter than the 300 s librdkafka `message.timeout.ms` → valid events are parked after ~5 min of broker outage. KL-17 refined to three reordering mechanisms. | Observed config + External docs; outage sequence is Inference |
| 03 | KL-40 (new): `ExecuteAsync` blocks in `Consume()` before its first `await`, so host start blocks on an idle topic | Runtime-confirmed (harness C1–C1c) |
| 04 | KL-41 (new): unknown event types are skipped on load while `Version` advances. KL-42 (new): `FindAsync` `version` = start position. | Observed; `CategoryDataIntegrityTests` 4/4 |
| 06 | No lock or statement timeouts, deadlines, or concurrency tokens exist anywhere | Observed (grep) |
| 07 | KL-43 (new): Catalog creates, variant adds, and dimension adds are not retry-safe | Observed |
| 09 | KL-44 (new): Catalog references are unvalidated. KL-45 (new): Inventory authorization is authentication-only *(historical; resolved for A4-4B Development/IntegrationTest scope — see update above)*. The gRPC tests replace JWT validation with a header scheme *(historical; RealJwtInventoryGrpcTests added by A4-4B)*. Search ignores tenant and published status. | Observed; Security.Abstractions 28/28 |
| 10 | KL-46 (no async tracing or pipeline metrics), KL-47 (outbox gauges freeze on batch failure), KL-48 (health checks ignore dependencies) | KL-46 B2 and KL-47 B1 runtime-confirmed; KL-48 Observed |
| 11 | No test uses a real Kafka broker (`Testcontainers.Kafka` unused); no test sends `ProductUpdatedEvent` through a handler; 188 non-Docker test executions passed in the 2026-12-14 Phase 3 session | Observed + run (historical) |
| 08 | `Inventory.Domain` has zero dependencies; the Catalog domain depends on MediatR/AutoMapper/FluentValidation and mixes contracts; every high-severity KL is in the Catalog projection path | Observed (`*.csproj`) |
| 12 | Read-model defects are recoverable by replay (low interest); KL-21 and KL-05/06 carry high interest; replay requires KL-11, KL-15, and KL-13 first | Synthesis |

## Verified findings (Phase 3, Topic 01)

| ID | Finding | Verification |
| --- | --- | --- |
| KL-11 | `ProductUpdatedEvent` is routed into MongoDB root creation → `InvalidDataException` → Permanent → DLQ on attempt 1. MongoDB product fields never update; Redis and Elasticsearch do. | **Runtime-confirmed** in-process (S1, S2a, S7, S8); the full path is traced in [Topic 01 §6.2](./learning/01-projection-idempotency-ordering-consistency.md#62-defect-trace-productupdatedevent-kl-11-runtime-confirmed-in-process) |
| KL-12 | The Elasticsearch handler uses the index API (`PUT _doc`) for updates; the `_update` branch is unreachable | Runtime-confirmed (S2b) |
| KL-14 | Redis applied the update while MongoDB failed (divergence across stores) | Runtime-confirmed (S2a) |
| KL-15 | `ModifiedCount == 0` → `SyncHandlerException` → Unclassified → 3 attempts → DLQ | Runtime-confirmed code path (S3, S6); the MongoDB no-op semantics are External |
| KL-17 | Reordering through relay retry | Vendor docs confirm that persistent subscriptions do not guarantee ordering under retry; not reproduced |
| KL-32 (new) | The classified exception depends on handler order (Cache → Elasticsearch → MongoDB) | Runtime-confirmed (S7, S8) |
| KL-33 (new) | Retryable and Unclassified share the same bounded budget, so outages dead-letter valid messages | Observed |
| KL-34 (new) | Redis write-through stores a lossy DTO (latent) | Runtime-confirmed (S2a) |
| KL-35 (new) | The test `Mongo_failure_propagates_from_the_read_model_handler` passes for the wrong reason | Runtime-confirmed (S5) |
| KL-36 (new) | When the root document is missing, `$set` handlers silently no-op while `$addToSet` handlers throw | Runtime-confirmed (S4) |

## Verified findings (Phase 3, Topic 05)

| ID | Finding | Verification |
| --- | --- | --- |
| KL-21 (corrected) | **Durability concern withdrawn.** The bare producer config inherits `acks=all` from librdkafka 2.15.0. The real limitation is that key = type name gives no per-entity ordering and at most 4 partitions, with no headers or sequence. | Runtime-confirmed O1 and O6 + External docs |
| KL-22 (lowered to L) | Release and Fulfill are effect-idempotent through the state machine (no second event); only the retry *response* is unstable | Observed + Test-asserted (Docker, not run) |
| KL-23 (reframed) | Documented scope, not an omission. The consequence is that events are not a complete ledger. | Observed (`ConcurrencyStrategy.md:31-34`) |
| KL-24 (strengthened) | The 60 s lease is shorter than the 300 s default `message.timeout.ms`; leases use app clocks | Observed + External; duplicate is Test-asserted (Docker, not run) |
| KL-37 (new) | No retention for published outbox rows or idempotency records; a whole-table metrics aggregate runs after every batch | Observed; performance impact is an Inference |
| KL-38 (new) | Quarantine is terminal and attempt-based, so an outage of about an hour quarantines valid events, with no requeue path | Observed + Inference |
| — | Deadlock-freedom by a consistent lock hierarchy (request → reservation row → balance keys (sorted) → balance rows) | Inference from lock-order analysis; the opposing-transfer case is Test-asserted (Docker, not run) |
| — | Client retries can never create duplicate events (replay paths never commit) | Observed |
| — | The background publisher runs with tenant `Guid.Empty`; the outbox is intentionally unfiltered | Observed |

## Corrections made to the AI knowledge base in Phase 3

- `ai/known-limitations.md`:
  - section headings fixed: KL-11…KL-16 belong to the projection pipeline, not "relay";
  - verification basis upgraded for KL-11, KL-12, KL-14, KL-15, and KL-17;
  - KL-32…KL-36 added.
- `ai/services/catalog-projection.md`:
  - Retryable and Unclassified are documented as having **identical** retry behavior;
  - the handler order and the masking risk are added;
  - the test-run status and KL-35 are added.
- `ai/build-test-run.md`: the NU1100 workaround is verified (an isolated `nuget.config` via `--configfile`). SyncService tests pass 56/56.
- Topic 05: `ai/known-limitations.md` (KL-21…KL-24 rewritten; KL-37 and KL-38 added); `ai/services/inventory.md` (verified facts, test status); `ai/messaging-map.md` (Inventory producer row); `ai/investigation-playbooks.md` (P5 quarantine note); `ai/change-impact-guide.md` (learning/05 + harness).
- Navigation: `ai/README.md`, `ai/change-impact-guide.md`, `ai/investigation-playbooks.md`, and `.github/copilot-instructions.md` now link to the learning KB.
- Topics 02–12:
  - `ai/known-limitations.md`: KL-39…KL-48 added; KL-03 extended (search, unset `ITenancyEntity.TenantId`) and its citation corrected (`CatalogApi.Product.cs:17` → `:18`).
  - `ai/build-test-run.md`: corrected the claim that Testcontainers provides Kafka; recorded all non-Docker results.
  - `RECONNAISSANCE.md`: Phase 3 corrections banner.
  - Deep-dive links added to `ai/services/catalog-write.md`, `ai/services/inventory.md`, `ai/cross-cutting.md`, `ai/architecture.md`, `ai/services/catalog-relay.md`, and `ai/services/catalog-projection.md`.
  - `EventStoreDBRepository.cs` append citation corrected in Topics 04 and 06 (`:98-103` → `:99-104`).

## Open questions

These are unresolved. Do not assume answers.

1. Is SyncService meant to run outside Aspire? Where do its MongoDB, Elasticsearch, and Redis connection strings come from? (KL-18)
2. Who consumes the `catalog` and `inventory.events` topics? (KL-27)
3. Is Catalog intended to be internal-only, and is it meant to be multi-tenant? (KL-03)
4. Are `nShop.Core.Constants`, `nShop.Core.Api.Abstractions`, and `nShop.Tenancy.Abstractions` planned or abandoned? `nShop.Security.Abstractions` is now wired into Inventory operation authorization (KL-29 partially resolved).
5. Does the EventStoreDB .NET client invoke the persistent-subscription handler sequentially? How soon is a `Nack(Retry)` event redelivered relative to later events? Answering this needs a real EventStoreDB. (KL-17)
6. **Partly answered:** the build works with an isolated nuget.org config, and every non-Docker suite passed in the historical 2026-12-14 session (188 executions). In that session the full solution build and Testcontainers projects were not run (Docker unavailable); later accepted A4 closure evidence for Inventory is recorded separately and was not rerun by Batch 1.
7. Is the lack of runtime migrations intended? (KL-31)
8. Is `ProductUpdatedEvent : ProductCreatedEvent` intentional, for example to share properties? Was the revision-guard rollout meant to continue past root creation? The commit history suggests a staged plan. (KL-06, KL-11, KL-13)
9. Partition counts and retention for `catalog-projection` and `catalog-projection-dlq` are not defined in the repo. They bound both replay windows and per-aggregate ordering capacity.
10. What are Inventory events for: notifications (re-read state) or state replication? The ordering requirements, and whether KL-21 and KL-23 matter, depend on this. (Topic 05 §8)
11. Is the API expected to run with ≥ 2 replicas? That determines whether KL-24 duplicates occur at all.
12. **A4-4B update:** Inventory enforces operation permissions for the nine gRPC operations in Development/IntegrationTest and the client no longer forwards ambient tokens. Who calls Inventory remains relevant to Production grant assignment (AD-11) and the still-open Production authority/revocation/audit decisions (AD-07/AD-14/AD-15).
13. Is product change history or audit a requirement? It is the main justification for event-sourcing Catalog. (Topic 08)
14. How is Inventory meant to be used locally? With no `Authority` in Development, real tokens probably cannot validate (Inference, Topic 09 §2.3).

## Areas needing deeper investigation

| Area | Why | How |
| --- | --- | --- |
| KL-17 under a real EventStoreDB | The only Topic 01 claim that is inference plus vendor docs | Docker: KurrentDB Testcontainer + a forced `ProduceAsync` failure |
| KL-15 and root-creation duplicates against a real MongoDB | The harness simulated `ModifiedCount=0`; `MongoDbRootCreationTests` were not run | Run `Tests/nShop.Catalog.MongoDb.IntegrationTests` with Docker |
| Kafka rebalance during long processing (F11) | Inference from Kafka semantics | Integration test with two consumers and a slow handler |
| Inventory PostgreSQL behavior (locks, `SKIP LOCKED`, leases, fencing, trigger-injected failures) | Topic 05 relies on Test-asserted but unexecuted evidence | Run `Tests/nShop.Inventory.IntegrationTests` with Docker |
| Lease vs real broker timeout (KL-24) and quarantine timing (KL-38) | Derived from library defaults | Docker Kafka + PostgreSQL: stop the broker and measure time-to-quarantine with 2 replicas |
| Outbox/metrics query plans at scale (KL-37) | Not measured | `EXPLAIN ANALYZE` with 1M rows (Topic 05 Exercise 5) |
| Integration topic `catalog` consumers | The duplicate and ordering semantics there matter to external consumers | Topic 02 |

## Validation log

| Date | Check | Result |
| --- | --- | --- |
| 2026-12-14 | `node docs/knowledge-base/tools/validate-kb.js` (links, anchors, and `path:line` citations across `docs/knowledge-base` and `.github`) | 0 errors, 272 citations, plus a manual review of the first cited line of every new citation |
| 2026-12-14 | `dotnet test Tests/nShop.Catalog.SyncService.Tests` (isolated `nuget.config`) | 56/56 passed |
| 2026-12-14 | Topic 01 runtime harness (`tools/verification/topic-01-projection`) | 15/15 CONFIRMED, reproducible from the repository location |
| 2026-12-14 | `dotnet test Tests/nShop.Inventory.UnitTests` (isolated `nuget.config`) | 58/58 passed |
| 2026-12-14 | Topic 05 harness (`tools/verification/topic-05-outbox`) | 7/7 CONFIRMED |
| 2026-12-14 | librdkafka v2.15.0 `CONFIGURATION.md` consulted (`acks`, `enable.idempotence`, `message.timeout.ms`, retries, partitioner) | Matches the loaded native version (O6); corrects KL-21 |
| 2026-12-14 | `validate-kb.js` after Topic 05 | 0 errors, 368 citations |
| 2026-12-14 | EventStoreDB 23.10 persistent-subscription docs consulted (ordering, checkpoint, park semantics) | Supports D1, D3, and KL-17 as External |
| 2026-12-14 (Phase 2) | Every Phase 2 citation and link | 0 errors / 198 citations |
| 2026-12-14 | Catalog.IntegrationTests (non-Docker filter) and `CategoryDataIntegrityTests` | 42/42 and 4/4 passed |
| 2026-12-14 | Topic 03 harness (`tools/verification/topic-03-consumer`) | 4/4 CONFIRMED |
| 2026-12-14 | `dotnet test Tests/nShop.Security.Abstractions.Tests` | 28/28 passed |
| 2026-12-14 | Topic 10 harness (`tools/verification/topic-10-observability`) | 2/2 CONFIRMED (B1 with a real `NpgsqlException` against a closed port) |
| 2026-12-14 | Vendor docs: EventStoreDB 23.10 server, .NET client v23.3, librdkafka 2.15.0 consumer configuration, Aspire.Confluent.Kafka 8.2.2 README | Used as External evidence (Topics 02, 03, 10) |
| 2026-12-14 | `validate-kb.js` after Topic 12 | 0 errors, 590 citations; the first cited line of each new range was spot-checked, and ranges starting on blank lines were corrected |
| 2026-12-15 | A4-4B documentation reconciliation; Inventory verification (historical run at commit `aeb0c340`) | UnitTests 184/184, IntegrationTests 145/145, builds 0 warnings/0 errors; Production remains blocked |
| 2026-12-15 | A4 closure audit accepted latest test evidence (after commit `503bd05`; not rerun by this documentation cleanup) | UnitTests 184/184, IntegrationTests 162/162; Production remains blocked |
| 2026-12-15 | A4-Final-1 documentation consistency cleanup; `node docs/knowledge-base/tools/validate-kb.js` | 0 errors, 12 pre-existing warnings, 605 citations |
| 2026-12-15 | Batch 1 controlled documentation remediation; `node docs/knowledge-base/tools/validate-kb.js` | Changed KB docs: 0 link/anchor/citation errors; 12 pre-existing warnings; 820 citations reported overall. The validator's 32 errors are confined to the untracked `audits/Master-Remediation-Backlog.md` bare filename/line references (not modified by Batch 1). No builds, tests, containers, or runtime harnesses were executed. |
| 2026-12-15 | Mission KB & Learning Roadmap: Vietnamese curriculum added (`vi/README.md`, architecture map, roadmap, 12 modules, progress/mastery, AI tutor, maintenance); curated-doc validation with `validate-kb.js` | Curated/changed docs: **0 errors, 0 warnings**; only the pre-existing untracked `audits/Master-Remediation-Backlog.md` retains 32 unresolved-citation errors / 1 blank/brace warning (not modified by mission); 820 citations overall. No application source, A4 decision status, tests, builds, containers or harnesses changed/executed by this mission. |
| 2026-12-15 | Mermaid render validation via `mmdc` 11.4.2 + `docs/knowledge-base/tools/validate-diagrams.mjs` across Knowledge Base | **66/66 diagrams rendered successfully** (0 failures; 37 in `vi/`, 29 in existing curated docs); diagram content checked manually against source/current-vs-proposed distinctions. Rendering proves syntax/rendering, not technical truth by itself. |

## Prioritized backlog

| Priority | Item | Phase |
| --- | --- | --- |
| **P1 (recommended next)** | Inventory integration closure evidence is recorded by A4 (184/184 UnitTests and 162/162 IntegrationTests including Docker/Testcontainers, commit `503bd05`; historical A4-4B 145/145), but not rerun by Batch 1. Remaining verification: run Catalog.IntegrationTests Docker/KurrentDB and Catalog.MongoDb.IntegrationTests, plus the KL-17/KL-39 real KurrentDB + Kafka experiments; retain historical vs current evidence separately. | 5 (verification) |
| P1 | Answer open questions 1, 3, 10, 12, and 13 with the repository owner. They change the severity of KL-18, KL-03, KL-21, and the Topic 08 verdict; question 12 also informs Production grant assignment (AD-11). | 3 (closure) |
| P2 | Phase 4 cross-cutting analysis, using Topic 12 as its starting point | 4 |
| P2 | `MAINTENANCE.md`: when to re-run each harness and the validator (see `ai/change-impact-guide.md`) | 6 |
| P3 | Real-broker experiments: Kafka ordering under producer retries; rebalance during slow processing (KL-19) | 5 |
