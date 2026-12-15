# Architecture

> Topic: System overview, components, runtime topology, workflows, and design styles · Last verified: 2026-12-14 · Status: Verified
> Related: [repository-map](./repository-map.md), [services/](./services/), [messaging-map](./messaging-map.md), [data-stores](./data-stores.md); deep dive: [Topic 08: architecture styles compared](../learning/08-architecture-styles-compared.md)

## System in one paragraph

nShop is a .NET 8 e-commerce backend with two **independent** bounded contexts that use deliberately different styles.

- **Catalog** uses event sourcing + CQRS. gRPC commands mutate aggregates that are persisted as EventStoreDB streams.
  An in-process relay copies persisted events to Kafka. A separate worker (SyncService) projects them into MongoDB,
  Elasticsearch, and Redis. The API's queries read MongoDB and Elasticsearch.
- **Inventory** uses Clean Architecture with relational state. gRPC commands run inside one PostgreSQL transaction
  under pessimistic locks, with idempotency records and a transactional outbox to Kafka.

The two contexts share only libraries (`nShop.Core`, the Kafka event bus, the Aspire defaults). They neither call nor
consume each other.

## Component diagram

```mermaid
flowchart LR
  subgraph CatalogApi[Catalog API process]
    G1[CatalogApi gRPC] --> MH[MediatR handlers] --> AGG[Product / Category aggregates]
    MH --> REPO[EventStoreDBRepository]
    RELAY[CatalogEventRelayHostedService<br/>2 persistent-subscription workers]
    G1 -. reads .-> RDR[Mongo readers]
    G1 -. search .-> ESC[Elastic client]
  end
  subgraph Sync[Catalog SyncService process]
    PULL[KafkaPullServiceWorker] --> NH[3 notification handlers]
  end
  subgraph InvApi[Inventory API process]
    G2[InventoryGrpcService + JWT] --> IH[MediatR handlers] --> DBX[(InventoryDbContext)]
    OBX[OutboxPublisherBackgroundService]
  end
  REPO --> ESDB[(EventStoreDB)]
  ESDB --> RELAY
  RELAY -->|catalog| K{{Kafka}}
  RELAY -->|catalog-projection| K
  K -->|catalog-projection| PULL
  PULL -->|DLQ| K
  NH --> MDB[(MongoDB)] & ELS[(Elasticsearch)] & RDS[(Redis)]
  RDR --> MDB
  ESC --> ELS
  DBX --> PG[(PostgreSQL)]
  OBX --> PG
  OBX -->|inventory.events| K
```

## Runtime topology (Aspire)

These resources come from `nShop.AppHost/AppHost.cs`:

| Resource | Type | Referenced by |
| --- | --- | --- |
| `cache` | Redis | catalog-api (unused) |
| `catalog-db-server` → `catalog-db`, `inventory-db` | PostgreSQL + data volume | catalog-api (`catalog-db`, unused); inventory-api (`inventory-db`) |
| `eventstore` | Custom container `eventstore/eventstore:23.10.1-jammy`, insecure, data and log volumes | catalog-api |
| `event-bus` | Kafka + Kafka UI | catalog-api, inventory-api |
| `elasticsearch` | Elasticsearch | catalog-api |
| `catalog-mongo-db` | MongoDB + data volume | catalog-api |
| `catalog-api`, `inventory-api` | Projects | — |
| *(missing)* `nShop.Catalog.SyncService` | — | KL-18 |

## Architectural boundaries and styles

| Aspect | Catalog | Inventory |
| --- | --- | --- |
| Style | Event sourcing + CQRS + DDD aggregates; "vertical" layout (handlers in the API project) | Clean Architecture (Domain ← Application ← Infrastructure ← Api) |
| Write consistency | Optimistic: the expected stream revision | Pessimistic: advisory locks + `SELECT … FOR UPDATE` + DB constraints |
| Event publication | Relay from the event store (no dual write) | Transactional outbox |
| Read path | Separate eventually-consistent read models | The same tables, read under tenant filters |
| Idempotency | Projection root creation only | Request ID / idempotency key + fingerprint |
| Auth / tenancy | None (KL-03) | JWT + `tenant_id` claim + A4-4B operation permissions (Development/IntegrationTest; Production blocked) |

## Critical workflows index

Each workflow is described in exactly one place.

| ID | Workflow | Detailed in |
| --- | --- | --- |
| W1 | Catalog command (create or update an aggregate) | [catalog-write § Execution flow](./services/catalog-write.md#execution-flow-create-example-createproduct) |
| W2 | EventStoreDB → Kafka relay | [catalog-relay § Per-event decision table](./services/catalog-relay.md#per-event-decision-table-both-handlers) |
| W3 | Kafka → read models | [catalog-projection § Consume loop](./services/catalog-projection.md#consume-loop-per-message) |
| W4 | Catalog read and full-text search | [catalog-write § RPC map](./services/catalog-write.md#rpc-map) |
| W5 | Inventory ReserveStock | [inventory § Execution flow](./services/inventory.md#execution-flow-reservestock) |
| W6 | Inventory idempotent stock operations | [inventory § Other flows](./services/inventory.md#other-flows-deltas-from-reservestock) |
| W7 | Inventory outbox publishing | [inventory § Outbox publishing](./services/inventory.md#outbox-publishing) |
| W8 | Startup `SystemStartedIntegrationEvent` | KL-09 |

## End-to-end Catalog data flow (create → visible in reads)

1. `CreateProduct` → stream `<guid>` revision 0 (W1).
2. The projection relay produces to `catalog-projection` with key `<guid>` and headers carrying revision 0 (W2). The
   integration relay produces `ProductCreatedIntegrationEvent` to `catalog`.
3. SyncService inserts `ProductDto`, indexes the Elasticsearch document, and sets the Redis key (W3).
4. `FindProductById` reads MongoDB, and `FulltextSearch` queries Elasticsearch (W4).

Latency is unbounded (eventual consistency). A client that reads its own write can get `NotFound`. A subsequent
`UpdateProduct` never reaches MongoDB (KL-11).
