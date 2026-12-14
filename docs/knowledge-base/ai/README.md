# AI Knowledge Base: Index

> Topic: Entry point for AI assistants · Last verified: 2026-12-14 · Status: Verified
> Read this page first, then open **only** the documents you need for your task.

## How to use this knowledge base

1. Find your task or keyword in the tables below.
2. Open the one to three documents listed for it.
3. Open the cited source files (`path:line`, relative to the repository root) and **verify** them against the current code.
   The `Last verified` date on each document tells you how stale it may be.
4. Widen the investigation only if the documents do not answer the question. If you find a discrepancy, update the document.

## Subsystem router

| If the task involves… | Read | Primary source roots |
| --- | --- | --- |
| Catalog gRPC API, commands, aggregates, EventStoreDB, error codes | [services/catalog-write.md](./services/catalog-write.md) | `Apis/Catalog/nShop.Catalog.Api/`, `Apis/Catalog/nShop.Catalog.Abstractions/`, `Infrastructure/EventStore/` |
| EventStoreDB → Kafka publishing, persistent subscriptions, park/retry | [services/catalog-relay.md](./services/catalog-relay.md) | `Apis/Catalog/nShop.Catalog.Api/Publishing/` |
| Read models, SyncService, MongoDB, Elasticsearch, Redis, DLQ | [services/catalog-projection.md](./services/catalog-projection.md) | `Apis/Catalog/nShop.Catalog.SyncService*/`, `Infrastructure/nShop.Infrastructure.KafkaPullService/` |
| Stock, reservations, idempotency, locks, outbox, JWT/tenant | [services/inventory.md](./services/inventory.md) | `Apis/Inventory/` |
| Topics, keys, headers, contracts, delivery guarantees | [messaging-map.md](./messaging-map.md) | — |
| Databases, collections, tables, indexes | [data-stores.md](./data-stores.md) | — |
| Configuration keys and connection strings | [configuration-map.md](./configuration-map.md) | — |
| Project layout, references, package versions | [repository-map.md](./repository-map.md) | — |
| Big picture, runtime topology, workflow index | [architecture.md](./architecture.md) | `nShop.AppHost/AppHost.cs` |
| Auth, tenancy, telemetry, error conventions, code style | [cross-cutting.md](./cross-cutting.md) | `nShop.ServiceDefaults/`, `nShop.AppDefaults/` |
| Build, test, local run | [build-test-run.md](./build-test-run.md) | `Tests/` |

## Task router

| Task | Start with | Then |
| --- | --- | --- |
| **Feature investigation** | The subsystem doc (entry points, RPC map) | [architecture](./architecture.md#critical-workflows-index) for cross-service flow |
| **Bug investigation** | [investigation-playbooks](./investigation-playbooks.md) | [known-limitations](./known-limitations.md): the bug may already be listed |
| **Impact analysis** | [change-impact-guide](./change-impact-guide.md) | The subsystem docs it names |
| **Code review** | [change-impact-guide](./change-impact-guide.md#cross-cutting-review-checklist) | [cross-cutting](./cross-cutting.md) conventions |
| **Technical debt assessment** | [known-limitations](./known-limitations.md) (severity-ranked) | [Learning KB](../learning/README.md) for trade-offs and alternatives |
| **Architecture understanding** | [architecture](./architecture.md) | [repository-map](./repository-map.md), then the subsystem docs |
| **Learning / design rationale** | [Learning index](../learning/README.md) (concept → repository maps) | e.g. [Topic 01: projection idempotency and ordering](../learning/01-projection-idempotency-ordering-consistency.md) |

## Keyword index

| Keyword | Document |
| --- | --- |
| `EventStoreDBRepository`, `WrongExpectedVersionException`, `Product`, `Category`, `CatalogApi`, `Result` | catalog-write |
| `$all`, persistent subscription, park, `Nack`, `CatalogEventTypeClassifier`, `x-event-id` | catalog-relay |
| `KafkaPullServiceWorker`, DLQ, `TaskWhenAllPublisher`, `ProjectionRevision`, `ProductDto`, `productindexdocument`, `IDistributedCache` | catalog-projection, data-stores; DLQ triage: [investigation-playbooks P7](./investigation-playbooks.md#p7-the-projection-consumer-is-sending-messages-to-catalog-projection-dlq) |
| `pg_advisory_xact_lock`, `FOR UPDATE`, `SKIP LOCKED`, `OperationRequestFingerprint`, `InventoryResult`, outbox, quarantine, `tenant_id` | inventory; outbox backlog: [investigation-playbooks P5](./investigation-playbooks.md#p5-inventory-events-are-not-appearing-in-kafka-or-the-outbox-queue-is-growing) |
| `IntegrationEvents`, `event_type`, `InventoryIntegrationEventDeserializer`, `event-type` header | messaging-map; contract-change impact: [change-impact-guide](./change-impact-guide.md) |
| `ServiceConnectionNames`, `ConnectionStrings`, `Catalog:EventRelay`, `Kafka:Retry` | configuration-map |
| `KL-xx` | known-limitations |

## Ground rules (repeated from [../README.md](../README.md))

- **Observed** means verified in source. **Inference** means reasoned from source. **Unverified** relies on external or runtime behavior.
- Do not repeat content between documents; link to it instead. The single sources are: limitations → `known-limitations.md`;
  relay operations → `Apis/Catalog/CATALOG-RELAY-OPERATIONS.md`; Inventory concurrency rationale →
  `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/ConcurrencyStrategy.md`.
- Open questions are tracked in [../PROGRESS.md](../PROGRESS.md#open-questions). Do not assume answers to them.
