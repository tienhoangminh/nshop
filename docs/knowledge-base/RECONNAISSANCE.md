# Phase 1: Repository Reconnaissance Report

> Topic: Repository investigation · Components: all · Last verified: 2026-12-14 · Status: Drafted
> Related: [PROGRESS.md](./PROGRESS.md), [Catalog relay operations](../../Apis/Catalog/CATALOG-RELAY-OPERATIONS.md),
> [Inventory concurrency strategy](../../Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/ConcurrencyStrategy.md)

Evidence is cited as `path:line` from the repository root. Claims are marked **Observed**, **Inference**,
**Assessment**, or **Unverified**.

> **Phase 2 corrections (2026-12-14).** This report is a historical snapshot. The verified, current findings are in
> [ai/known-limitations.md](./ai/known-limitations.md) (KL-xx IDs, with a Phase 1 ID cross-reference). The corrections are:
> - **F9:** only the *file* `ProductunUnpublishedEvent.cs` is misspelled. The persisted class name `ProductUnpublishedEvent` is correct.
> - **F5 was understated:** product updates never reach MongoDB at all (KL-11).
> - §3 "18 RPCs": 18 are declared, but only 15 are implemented (KL-01).
>
> **Phase 3 corrections (2026-12-14).**
> - §2 and §6 "Testcontainers … Kafka": `Testcontainers.Kafka` is referenced but never used, so no test runs against a real broker ([Topic 11](./learning/11-testing-with-real-infrastructure.md#21-inventory-of-suites)).
> - The F-level Kafka durability concern for Inventory was withdrawn: librdkafka 2.15.0 defaults to `acks=all` (KL-21, Topic 05).

---

## 1. Purpose and business domain

nShop is an e-commerce backend made up of two bounded contexts. Each has its own persistence model:

| Bounded context | Business responsibility | Persistence style |
| --- | --- | --- |
| **Catalog** | Categories, products, variation dimensions, variants, prices, and publish/unpublish lifecycle | Event sourcing (EventStoreDB) with CQRS read models (MongoDB, Elasticsearch, Redis) |
| **Inventory** | Per-tenant, per-warehouse, per-variant stock: receive, adjust, return, transfer, reserve, release, fulfill | Relational state (PostgreSQL with EF Core) and a transactional outbox to Kafka |

There is no order, cart, payment, identity, or front-end component (**Observed**: these projects are absent from
`nShop.sln`). The repository looks like a learning or reference platform that is under active hardening.
Recent commits concentrate on relay reliability, Kafka retries and DLQ, projection revisions, and JWT hardening
(**Inference** from `git log`).

## 2. Technology stack (verified from csproj files)

| Area | Technology / version | Evidence |
| --- | --- | --- |
| Runtime | .NET 8 (`net8.0`) for all 33 projects; the local machine SDK is 10.0.114 and there is no `global.json` | all `*.csproj` |
| Orchestration (dev) | .NET Aspire AppHost SDK 13.3.0 | `nShop.AppHost/nShop.AppHost.csproj:1` |
| API transport | gRPC (`Grpc.AspNetCore` 2.57.0 in Catalog; 2.80.0 in Inventory), HTTP/2 only | Catalog/Inventory `.csproj`, `Apis/Catalog/nShop.Catalog.Api/appsettings.json` |
| In-process messaging | MediatR 12.4.1 (Catalog API, Inventory) **and** 14.1.0 (KafkaPullService) | package refs |
| Event store | EventStoreDB client 23.3.9; container `eventstore/eventstore:23.10.1-jammy`; tests use KurrentDB Testcontainers | `Infrastructure/EventStore/...csproj`, `Aspire/nShop.Aspire.EventStoreDB/EventStoreDBResourceBuilderExtensions.cs:57-62` |
| Broker | Kafka with Confluent.Kafka 2.15.0 and Kafka UI in Aspire | `nShop.AppHost/AppHost.cs:14` |
| Read models | MongoDB (Aspire driver 13.4.0), Elasticsearch client 8.19.4, Redis distributed cache | SyncService / Catalog API csproj |
| Relational | PostgreSQL with EF Core / Npgsql 8.0.11 and 5 migrations | `Apis/Inventory/nShop.Inventory.Infrastructure/...` |
| Mapping/validation | AutoMapper 13.0.1, FluentValidation | `Apis/Catalog/nShop.Catalog.Api/Bootstrapping/RegisterServicesExtensions.cs:24-30` |
| Auth | JWT bearer 8.0.11 (Inventory only) | `Apis/Inventory/nShop.Inventory.Api/Program.cs:37-54` |
| Observability | OpenTelemetry (logs, metrics, traces) through ServiceDefaults/AppDefaults with an OTLP exporter; custom outbox meter | `nShop.ServiceDefaults/Extensions.cs:47-95`, `Apis/Inventory/nShop.Inventory.Api/Program.cs:56-57` |
| Tests | xUnit, Testcontainers 4.17.0 (PostgreSQL, MongoDB `mongo:7.0`, KurrentDB, Kafka) | `Tests/*` |

**Not present (Observed):** no CI pipeline, no Dockerfiles, no Kubernetes or IaC manifests, no `Directory.Build.props`,
and no central package management. "Deployment" is the local Aspire AppHost only.

## 3. Component inventory

```mermaid
flowchart LR
  subgraph Catalog
    CApi[nShop.Catalog.Api<br/>gRPC + relay hosted service]
    CSync[nShop.Catalog.SyncService<br/>Kafka worker]
  end
  subgraph Inventory
    IApi[nShop.Inventory.Api<br/>gRPC + JWT + outbox worker]
  end
  ESDB[(EventStoreDB)]
  K{{Kafka}}
  Mongo[(MongoDB)]
  ES[(Elasticsearch)]
  Redis[(Redis)]
  PG[(PostgreSQL inventory-db)]

  CApi -- append events --> ESDB
  ESDB -- "persistent subs on $all" --> CApi
  CApi -- "topic: catalog (integration)" --> K
  CApi -- "topic: catalog-projection" --> K
  K -- catalog-projection --> CSync
  CSync --> Mongo & ES & Redis
  CApi -- reads --> Mongo
  CApi -- fulltext --> ES
  IApi -- tx + outbox --> PG
  IApi -- "topic: inventory.events" --> K
```

| Component | Responsibility | Key sources |
| --- | --- | --- |
| `nShop.Catalog.Api` | gRPC `CatalogService` (18 RPCs), MediatR command handlers, event relays from EventStoreDB to Kafka | `Apis/Catalog/nShop.Catalog.Api/Program.cs`, `CatalogApi*.cs`, `Handlers/`, `Publishing/`, `Protos/catalog.proto:8-25` |
| `nShop.Catalog.Abstractions` | Aggregates (`Product`, `Category`), domain events, integration events, `ProductIndexDocument` | `Apis/Catalog/nShop.Catalog.Abstractions/` |
| `nShop.Catalog.SyncService` | Worker that consumes `catalog-projection` and projects to MongoDB, Elasticsearch, and Redis | `Apis/Catalog/nShop.Catalog.SyncService/Program.cs`, `Handlers/` |
| `nShop.Catalog.SyncService.MongoDb` / `.ReadModels.MongoDb` | MongoDB projection writer / reader | `MongoDbReadModelSyncEventHandler.cs`, `MongoDbReadModelSyncDataReader.cs` |
| `nShop.Catalog.ProjectionBus.Kafka`, `nShop.Infrastructure.EventBus.Kafka` | Kafka producers for the projection topic and the integration topic | `KafkaProjectionBus.cs`, `KafkaEventBus.cs` |
| `nShop.Infrastructure.KafkaPullService` | Generic sequential Kafka consumer with manual commits, bounded retry, and a DLQ envelope | `KafkaPullServiceWorker.cs` |
| `nShop.Infrastructure.EventStore.EventStoreDB` | `IEventRepository` implementation with optimistic concurrency on appends | `Infrastructure/EventStore/nShop.Infrastructure.EventStore.EventStoreDB/EventStoreDBRepository.cs:72-111` |
| `nShop.Inventory.{Domain,Application,Infrastructure,Api,Client}` | Clean-architecture layering; MediatR handlers return `InventoryResult<T>` | `Apis/Inventory/` |
| `nShop.Core` | Seedwork (`IAggregate`, `IDomainEvent`, `IEventRepository`, `Result`), stream/event-type name mappers, projection revision classifier | `nShop.Core/` |
| `nShop.Security.Abstractions` | Actor and execution-context records (request, tenant, system), with tests | `nShop.Security.Abstractions/` |
| `nShop.Tenancy.Abstractions` | Tenant, host-name matchers, tenant resolvers | `Tenancy/nShop.Tenancy.Abstractions/` |
| `nShop.AppHost` / `ServiceDefaults` / `AppDefaults` / `Aspire.EventStoreDB` | Local orchestration, OpenTelemetry/health/resilience defaults, custom EventStoreDB Aspire resource | root projects |
| `nShop.Core.Constants`, `nShop.Core.Api.Abstractions` | **Placeholders**: each contains only an empty `Class1` | `*/Class1.cs` |

## 4. Critical workflows identified

| # | Workflow | Entry point | Why it is critical |
| --- | --- | --- | --- |
| W1 | Catalog command (for example, `CreateProduct`) | `CatalogApi.Product.cs:7-20` → `CreateProductCommandHandler.cs:14-23` → `EventStoreDBRepository.AddAsync` (`NoStream`) | Source of truth for the catalog; optimistic concurrency |
| W2 | EventStoreDB → Kafka relay (two persistent subscriptions on `$all`) | `CatalogEventRelayHostedService.cs:38-76`, `IntegrationEventRelayHandler.cs`, `ProjectionEventRelayHandler.cs` | Reliability core: ownership classification, ack/park/retry, produce-before-ack, at-least-once |
| W3 | Projection: Kafka → MongoDB/Elasticsearch/Redis | `KafkaPullServiceWorker.cs:34-157` → MediatR `TaskWhenAllPublisher` (`Apis/Catalog/nShop.Catalog.SyncService/Program.cs:25-29`) | Read-model correctness, idempotency, ordering, DLQ |
| W4 | Catalog reads and full-text search | `CatalogApi.cs`, `CatalogApi.FulltextSearch.cs:9-58` | Eventual consistency, as seen by clients |
| W5 | Inventory `ReserveStock` | `InventoryGrpcService` → `ReserveStockCommandHandler.cs:18-91` | Advisory locks + `SELECT ... FOR UPDATE`, request-ID idempotency, outbox in the same transaction |
| W6 | Inventory idempotent stock operations (receive/adjust/return/transfer) | `OperationRequestFingerprint.cs:8-32`, operation-request repository | SHA-256 payload fingerprints; `AlreadyExists` on key reuse with a different payload |
| W7 | Inventory outbox publishing | `OutboxPublisher.cs`, `OutboxMessageRepository.cs:13-46` | `FOR UPDATE SKIP LOCKED` claims, lease, backoff, quarantine at 10 attempts, metrics |
| W8 | Startup `SystemStartedIntegrationEvent` | `Apis/Catalog/nShop.Catalog.Api/Program.cs:23-27`, `SystemEventsExtensions.cs` | Published directly through `IEventBus`, bypassing EventStoreDB |

## 5. Significant findings (to be deepened in later phases)

The confidence column means: **High** = directly observed; **Medium** = observed code plus an inference about its effect.

| ID | Finding | Evidence | Type / confidence |
| --- | --- | --- | --- |
| F1 | The AppHost does **not** register `nShop.Catalog.SyncService`. Under Aspire, no process consumes `catalog-projection`, so MongoDB, Elasticsearch, and Redis read models are never populated. | `nShop.AppHost/AppHost.cs:23-50`; SyncService only appears in the sln | Observed; impact is an Inference · High |
| F2 | The Redis connection name does not match. AppHost names the resource `cache`, but SyncService reads `ServiceConnectionNames.Redis = "redis"`. Catalog API references `cache` but does not use Redis. | `AppHost.cs:8,25`; `nShop.Shared/ServiceConnectionNames.cs:10`; `Apis/Catalog/nShop.Catalog.SyncService/Program.cs:32` | Observed · High |
| F3 | Catalog API references Postgres `catalog-db`, but no Catalog code uses Npgsql or EF Core (leftover from an earlier design). | `AppHost.cs:17-18,26` | Observed · High |
| F4 | Catalog API has no authentication or authorization, and it does not call `MapDefaultEndpoints` (no `/health`). Inventory has both. | `Apis/Catalog/nShop.Catalog.Api/Program.cs`; compare `Apis/Inventory/nShop.Inventory.Api/Program.cs:63-67` | Observed · High |
| F5 | Projection idempotency covers **root creation only**. MongoDB updates filter by ID only, with no revision guard. Elasticsearch and Redis writes have no revision guard. Handlers run **concurrently** through `TaskWhenAllPublisher`, so a failure can leave a partial cross-store write before a retry. | `MongoDbReadModelSyncEventHandler.cs:106-122,519-540`; `CacheSyncNotificationHandler.cs:26-51`; `Apis/Catalog/nShop.Catalog.SyncService/Program.cs:28` | Observed; risk is an Assessment · High |
| F6 | `ProductDeletedEvent` writes **empty bytes** to Redis instead of removing the key. Other product events remove the key. | `CacheSyncNotificationHandler.cs:40-51` | Observed · High |
| F7 | The Inventory Kafka producer uses a bare `ProducerConfig` (no explicit `acks=all` or idempotence), unlike Catalog. | `Apis/Inventory/nShop.Inventory.Infrastructure/DependencyInjection.cs:43-47` vs `RegisterServicesExtensions.cs:35-39` | Observed · High |
| F8 | No in-repo consumers exist for the integration topics `catalog` and `inventory.events`. Catalog and Inventory do not communicate. | grep; `Apis/Inventory/nShop.Inventory.Infrastructure/DependencyInjection.cs:42` | Observed · Medium (external consumers unknown) |
| F9 | Event type names are persisted as CLR full names, so renaming a type breaks replay. The misspelled `ProductunUnpublishedEvent` is effectively frozen in history. | `nShop.Core/DefaultEventTypeNameMapper.cs:7-29`; `DomainEvents/ProductunUnpublishedEvent.cs` | Observed; risk is an Assessment · High |
| F10 | The relay retries Kafka failures with `Nack(Retry)` and `MaxRetryCount=10`. The behavior after the server-side retry limit (EventStoreDB parks the event) is server semantics and is not tested here. | `EventRelayOptions.cs:28`; `IntegrationEventRelayHandler.cs:188,196` | Observed + Unverified server behavior |
| F11 | Full-text search uses a term match on `Name` and has a TODO to apply filters. | `CatalogApi.FulltextSearch.cs:21-27` | Observed · High |
| F12 | Package versions drift: MediatR 12.4.1 vs 14.1.0; Aspire integrations at 8.2.2, 13.3.0, and 13.4.x; `Grpc.AspNetCore` at 2.57.0 vs 2.80.0. No central package management. | csproj files | Observed · High. MediatR ≥13 licensing terms are **Unverified** and should be checked. |
| F13 | Tenancy is enforced in Inventory (JWT `tenant_id` claim, EF query filters, write validation). Catalog has no tenant enforcement, although `ProductIndexDocument` has a `TenantId`. | `HttpInventoryTenantContext.cs:9-21`; `InventoryDbContext.cs:21-38,89-103`; `ProductIndexDocument.cs` | Observed; Catalog intent is Unverified |
| F14 | The `SystemStartedIntegrationEvent` is published on every Catalog API start, directly to Kafka (not through EventStoreDB or an outbox). | `Apis/Catalog/nShop.Catalog.Api/Program.cs:23-27` | Observed · High |
| F15 | The SyncService is a single sequential consumer with inline retry. A long retry blocks its partitions and can delay rebalance. There are no rebalance callbacks. This is acknowledged in the existing ops doc. | `KafkaPullServiceWorker.cs:34-131`; `CATALOG-RELAY-OPERATIONS.md` | Observed · High |

### Strengths observed (to be evaluated in Phase 3)

- **Produce-before-ack relay:** the relay produces with `acks=all` and idempotence, parks malformed events, and uses explicit
  start-position cutover. Its operational semantics are documented honestly in `CATALOG-RELAY-OPERATIONS.md`.
- **Kafka consumer:** manual offset commits after success or a confirmed DLQ write, failure categories, and a rich DLQ envelope.
- **Inventory database protections:** database-level CHECK constraints (reserved ≤ on-hand), tenant query filters,
  immutable movements, an outbox in the same transaction, `SKIP LOCKED` claiming, quarantine, and outbox metrics.
- **Tests run against real infrastructure:** Testcontainers cover PostgreSQL, MongoDB, EventStoreDB/KurrentDB, and Kafka.
  There are about 270 `[Fact]`/`[Theory]` attributes across 6 test projects.

## 6. Build and test status

- `dotnet build nShop.sln` **failed in this environment** with NU1100. The machine's NuGet `PackageSourceMapping`
  excludes nuget.org for these packages. This is an **environment issue, not a repository defect**. Build health is
  **Unverified** until it is run with a plain nuget.org source configuration.
- Integration tests need a Docker-compatible runtime (Testcontainers).

## 7. Relevant engineering topics (topic inventory)

| Category | Relevant topics present in the repository | Not applicable / absent |
| --- | --- | --- |
| Architecture | DDD aggregates; event sourcing + CQRS (Catalog); Clean Architecture (Inventory); contrasting styles in one repo; service boundaries; shared seedwork coupling | Microservices runtime infrastructure (no gateway or service mesh) |
| Messaging | EventStoreDB persistent subscriptions; relay; Kafka producers (acks/idempotence), keys and partition ordering; consumer groups; manual commits; retry/backoff; DLQ; at-least-once; transactional outbox; schema/type-name evolution | Kafka transactions / exactly-once, schema registry |
| Database | Optimistic concurrency (expected stream revision); pessimistic locks (advisory + `FOR UPDATE`); `SKIP LOCKED`; idempotency keys and fingerprints; CHECK constraints; EF Core migrations; MongoDB unique-key root creation; projection revisions | — |
| Backend | gRPC API design and status mapping; MediatR pipeline; hosted/background services; Result pattern vs exceptions; config validation at startup | REST, middleware-heavy pipelines |
| Security | JWT validation, tenant-from-claim, token forwarding interceptor (Inventory); absence of auth in Catalog | Secrets management (only Aspire parameters) |
| Observability | OpenTelemetry, OTLP, custom meters (outbox), health checks (dev-only), structured logs | Alerting, dashboards |
| Testing | Unit vs integration; Testcontainers; fakes for Kafka/subscription contexts | Contract tests, E2E |
| DevOps | Aspire local orchestration, custom Aspire resource | CI/CD, containers, K8s, IaC (gap to document) |

## 8. Proposed Knowledge Base structure

The structure adapts the suggested template. Per-service documents replace several thin global documents, and closely
related topics are merged. The aim is fewer, deeper documents.

```text
docs/knowledge-base/
  README.md                     entry point + rules (exists)
  RECONNAISSANCE.md             this report (exists)
  PROGRESS.md                   tracker + backlog (exists)
  MAINTENANCE.md                update workflow, path→doc impact map (Phase 6)
  ai/
    README.md                   ≤1 page router: task → document
    repository-map.md           projects, folders, entry points, sln layout
    architecture.md             system overview, components, dependency map, diagrams
    services/
      catalog-write.md          gRPC, commands, aggregates, EventStoreDB
      catalog-relay.md          persistent subscriptions → Kafka (links to CATALOG-RELAY-OPERATIONS.md)
      catalog-projection.md     SyncService, KafkaPullService, MongoDB/ES/Redis
      inventory.md              API, domain, handlers, persistence, outbox, client
    workflows.md                W1–W8 traces with sequence diagrams
    messaging-map.md            topics, keys, headers, producers/consumers, groups, DLQ
    data-stores.md              EventStoreDB streams, Mongo collections, ES index, Redis keys, PG schema
    configuration-map.md        every config key, default, source, required?
    build-test-run.md           build/test commands, containers, Aspire run, known env issues
    cross-cutting.md            observability, security, tenancy, conventions
    known-limitations.md        F1–F15 + future findings, with status
    investigation-playbooks.md  "projection missing", "relay stuck", "outbox quarantined", ...
    change-impact-guide.md      path → affected components/docs/tests
  learning/
    README.md                   study path (suggested order)
    01-event-sourcing-and-cqrs.md
    02-reliable-event-relay.md          persistent subs, ack/park, produce-before-ack
    03-kafka-consumers-retry-dlq.md
    04-projection-idempotency-and-ordering.md
    05-transactional-outbox.md
    06-concurrency-control.md           optimistic (ESDB) vs pessimistic (PG locks)
    07-idempotent-apis.md               request IDs, fingerprints
    08-architecture-styles-compared.md  ES/CQRS Catalog vs Clean Architecture Inventory
    09-multitenancy-and-security.md
    10-observability-and-operations.md
    11-testing-with-real-infrastructure.md
    12-technical-debt-and-tradeoffs.md
.github/
  copilot-instructions.md       short: navigation to ai/README.md + verification rules (Phase 2)
  instructions/catalog.instructions.md, inventory.instructions.md (scoped, optional)
```

**Merged on purpose:** `system-overview`, `component-catalog`, and `dependency-map` go into `architecture.md`.
`business-domains` and `core-workflows` go into `workflows.md`. `database-map` goes into `data-stores.md`.
`security`, `observability`, and `coding-conventions` go into `cross-cutting.md`; they will be split if they grow.
`technology-stack` is folded into `repository-map.md`.

## 9. Areas requiring deeper analysis and why

1. **Projection correctness (W3, F5, F6):** this area has the highest correctness risk. The revision classifier exists
   but is applied only to root creation. It needs a precise analysis of ordering (key = stream ID gives per-aggregate
   ordering within a partition), duplicates, and partial writes across three stores.
2. **Relay semantics (W2, F10):** this is the reliability core. The checkpoint vs ack timing, the behavior when the
   retry limit is exhausted, and the system-event ACK path all need confirmation.
3. **Inventory concurrency and idempotency (W5–W7):** the repository's richest database engineering. It needs a
   lock-ordering and deadlock analysis for `TransferStock` (two balances) and a check of the lease-expiry race in the
   outbox.
4. **Runtime composition (F1–F3):** confirm whether the SyncService is meant to run outside Aspire, and how its
   MongoDB, Elasticsearch, and Redis connection strings are supplied.
5. **Aggregate invariants and concurrency on update (W1):** load → mutate → `UpdateAsync(expectedVersion)` behavior on
   conflict, and how conflicts surface as gRPC statuses.
6. **Security posture (F4, F13):** whether Catalog is intended to be internal-only, and how Catalog tenancy is meant to work.

## 10. Uncertainties

- Intended deployment target, environments, and the external consumers of `catalog` and `inventory.events`
  (no evidence in the repository).
- Whether the placeholder projects (`Core.Constants`, `Core.Api.Abstractions`) and `Tenancy.Abstractions` are planned
  or abandoned.
- Real build/test health (blocked by the local NuGet source mapping).
- EventStoreDB server behavior after `MaxRetryCount` (external semantics; needs a test or official docs).
