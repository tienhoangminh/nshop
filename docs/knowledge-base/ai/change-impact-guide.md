# Change Impact Guide

> Topic: Changed path → affected behavior, tests, and KB documents · Last verified: 2026-12-15 (A4-4B security rows) · Status: Verified
> Related: [known-limitations](./known-limitations.md), [README](./README.md)

Use this guide for impact analysis, code review, and **knowledge-base maintenance**. Learning documents cite source lines too, so check them with `node docs/knowledge-base/tools/validate-kb.js` after any documentation/source change (run it separately from test/build approval). When a change touches a path in the
left column, re-verify the listed documents and update their `Last verified` date.

Maintenance rules:
- Use the claim/evidence vocabulary in [learning/README.md](../learning/README.md#evidence-labels-authoritative-definition). Keep historical execution records separate from current/latest recorded evidence.
- Do not treat document `Verified` as learner mastery, production readiness, or approval of A4 decisions. Preserve Pending/Proposed/Deferred/Production-blocker statuses and take decision authority only from the [A4 decision register](../A4-3B-3.3-Decision-Register.md) and [V1 baseline](../A4-3B-3.2-V1-Baseline-and-Authorization-Principle-Contract.md).
- Update the affected learning topic's prerequisite/status metadata when adding/reordering topics; keep [learning/README.md](../learning/README.md) as the current graph/order authority.

| Changed path (glob) | Behavioral impact to check | Tests to run | KB docs to re-verify |
| --- | --- | --- | --- |
| `Apis/Catalog/nShop.Catalog.Abstractions/DomainEvents/**` | **Persisted contract.** Renames break replay, the relay, and the projection (KL-05, KL-41). Property renames or type changes alter the stored JSON shape: events are written with default `JsonSerializer` options using the runtime type (`Infrastructure/EventStore/nShop.Infrastructure.EventStore.EventStoreDB/EventStoreDBRepository.cs:79-80`), the projection relay forwards the stored bytes unchanged, and every old event must still deserialize in the aggregate, both relay handlers, and SyncService (no event versioning exists; the only upcast is `NormalizeLegacyParentId`). Inheritance changes do not change stored names or JSON, but they change every `is X` dispatch (KL-06, KL-11, KL-12). New events need a relay mapping or exclusion, plus MongoDB, Elasticsearch, and Redis handling. | Catalog.IntegrationTests (Relay, EventStoreDB), SyncService.Tests | catalog-write, catalog-relay, catalog-projection, messaging-map, learning/04 |
| `Apis/Catalog/nShop.Catalog.Abstractions/Aggregates/**` | Invariants run during replay; a stricter rule can make existing streams unloadable | Catalog.IntegrationTests | catalog-write |
| `Apis/Catalog/nShop.Catalog.Abstractions/IntegrationEvents/**`, `Apis/Catalog/nShop.Catalog.Api/AutoMapperProfiles/**` | External contract on topic `catalog`; mapping failures park events | `CatalogEventRelayTests` | catalog-relay, messaging-map |
| `Apis/Catalog/nShop.Catalog.Api/Protos/catalog.proto`, `CatalogApi*.cs` | Public API; status mapping | `CatalogApiMappingTests` | catalog-write, learning/07, learning/09 |
| `Apis/Catalog/nShop.Catalog.Api/Handlers/**` | Error mapping (KL-02), concurrency | `CatalogDependencyRegistrationTests`, `CatalogApiMappingTests` | catalog-write, known-limitations, learning/04, learning/07 |
| `Apis/Catalog/nShop.Catalog.Api/Publishing/**` | At-least-once, ack/park semantics, subscription settings (existing groups are **not** updated) | `CatalogEventRelayTests`, `EventRelayOptionsTests`, `PersistentSubscriptionRelayIntegrationTests` | catalog-relay, `Apis/Catalog/CATALOG-RELAY-OPERATIONS.md`, learning/02 |
| `Infrastructure/EventStore/**`, `nShop.Core/Default*Mapper.cs` | Stream and type naming (persisted) | `EventStoreDBTests` | catalog-write, data-stores, learning/04, learning/06 |
| `Infrastructure/nShop.Infrastructure.KafkaPullService/**` | Commit, retry, and DLQ semantics for all consumers | `KafkaPullServiceWorkerTests`; re-run the Topic 01 and Topic 03 harnesses | catalog-projection, messaging-map, learning/01, learning/03 |
| `Apis/Catalog/nShop.Catalog.SyncService*/**`, `Apis/Catalog/nShop.Catalog.ReadModels.MongoDb/**`, `nShop.Core/Projection*.cs` | Read-model correctness and idempotency (KL-11…KL-16) | SyncService.Tests, MongoDb.IntegrationTests; re-run `docs/knowledge-base/tools/verification/topic-01-projection` | catalog-projection, data-stores, learning/01 |
| `Apis/Catalog/nShop.Catalog.Client.Abstractions/Dtos/**` | MongoDB document shape (legacy BSON), Redis payload | `MongoDbRootCreationTests` | data-stores |
| `Apis/Inventory/nShop.Inventory.Domain/**` | Stock invariants; numeric precision | Inventory.UnitTests | inventory |
| `Apis/Inventory/nShop.Inventory.Application/IntegrationEvents/**` | **Persisted and external contract.** The outbox stores `EventType = FullName` and the JSON payload (`Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/OutboxMessage.cs:34-40`); the publisher accepts only the four whitelisted `FullName`s (`Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/InventoryIntegrationEventDeserializer.cs:10-30`), so renaming or moving a type quarantines every pending row of the old name (KL-38: no requeue). The Kafka key is the type name (KL-21). Field changes reach external `inventory.events` consumers (KL-27). | Inventory.UnitTests, `OutboxPublisherTests`; re-run `docs/knowledge-base/tools/verification/topic-05-outbox` | inventory, messaging-map, learning/05 |
| `Apis/Inventory/nShop.Inventory.Application/Handlers/**` | Lock order, idempotency, outbox inclusion | Inventory.UnitTests, `StockOperationTests`, `StockReservationWorkflowTests` | inventory, learning/05, learning/06, learning/07 |
| `Apis/Inventory/nShop.Inventory.Application/Authorization/**`, `nShop.Security.Abstractions/**` | Nine-permission map, exact Actor+Tenant+Permission authorization, fail-closed behavior, execution contexts | Authorization UnitTests, `InventoryGrpcTests`, `RealJwtInventoryGrpcTests` | inventory, cross-cutting, learning/09, learning/12 |
| `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/**` (incl. Migrations) | Schema, constraints, tenant filters; migrations are not applied automatically (KL-31) | `InventoryPersistenceTests` | inventory, data-stores, learning/09 |
| `Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/**`, `Infrastructure/nShop.Infrastructure.EventBus.Kafka/**` | Outbox delivery, Kafka key and config (KL-21) | `OutboxPublisherTests`; re-run `docs/knowledge-base/tools/verification/topic-05-outbox` and `topic-10-observability` | inventory, messaging-map, learning/05, learning/10 |
| `Apis/Inventory/nShop.Inventory.Api/**` | Authentication, actor/tenant resolution, gRPC error mapping, environment/authority startup policy | `InventoryGrpcTests`, `RealJwtInventoryGrpcTests` | inventory, cross-cutting, learning/09 |
| `nShop.AppHost/**`, `nShop.Shared/ServiceConnectionNames.cs` | Resource names ↔ connection-string names (KL-18) | none (manual run) | architecture, configuration-map |
| `nShop.ServiceDefaults/**`, `nShop.AppDefaults/**` | Telemetry, health, resilience for every service | none | cross-cutting, learning/10 |
| `**/*.csproj` | Version drift (KL-28), project graph | full build | repository-map, learning/08 |
| `Tests/**` | Test fidelity and coverage (KL-35) | the changed suite | build-test-run, learning/11 |
| `docs/knowledge-base/ai/known-limitations.md` (new or retired KL) | Debt prioritization | `validate-kb.js` | learning/12 (tiers), learning/README |

## Cross-cutting review checklist

- Does a new consumer handle duplicates? Every hop is at-least-once ([messaging-map](./messaging-map.md#delivery-guarantees)).
- Does a new Catalog read path depend on the read models? Remember KL-11, KL-13, and KL-18.
- Does a new Inventory mutation take the balance advisory lock **before** `FOR UPDATE`, and lock multiple balances in a deterministic order?
- Is the tenant taken from a trusted source (the claim), never from the request body?
- Does every new externally invokable Inventory request have an exact permission mapping and no bypass path? Do not introduce unmapped requests, caller bypass flags, nested privileged sends, or System tenant access.
- Does a new Inventory query filter by tenant explicitly? Repositories pass `tenantId` into every LINQ predicate **and**
  every raw SQL statement (`FromSqlInterpolated`, `pg_advisory_xact_lock` keys), for example
  `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Repositories/StockBalanceRepository.cs:38-44`. Do not
  rely on the EF global query filter alone: `ExecuteSql*` statements are not filtered, and the publisher runs with tenant
  `Guid.Empty` (learning/09).
