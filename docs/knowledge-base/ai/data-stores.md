# Data Stores Map

> Topic: Every persistent store, its schema, and who reads and writes it · Last verified: 2026-12-14 · Status: Verified
> Related: [messaging-map](./messaging-map.md), [configuration-map](./configuration-map.md)

| Store (connection name) | Writer | Reader | Schema / shape | Consistency control |
| --- | --- | --- | --- | --- |
| **EventStoreDB** (`eventstore`) | Catalog API command handlers | Catalog API (aggregate load), relay (`$all`) | Stream per aggregate GUID; events typed by CLR FullName; persistent-subscription groups `catalog-integration` and `catalog-projection` | Expected revision on append |
| **MongoDB** (`catalog-mongo-db`), database `Catalog` | SyncService (`MongoDbReadModelSyncEventHandler`) | Catalog API (`MongoDbReadModelSyncDataReader<T>`, `FindByIdAsync` only) | Collections `ProductDto` and `CategoryDto` (`Apis/Catalog/nShop.Catalog.Client.Abstractions/Dtos/`); `_id` = `Id`; `ProjectionRevision` (default −1 = legacy), `LastEventId`. **No explicit indexes are created.** | `_id` uniqueness for root creation only (KL-13) |
| **Elasticsearch** (`elasticsearch`) | SyncService | Catalog API `FulltextSearch` | Index `productindexdocument`; doc `{Id, TenantId, Name, Slug, Description}` (`Apis/Catalog/nShop.Catalog.Abstractions/Elasticsearch/ProductIndexDocument.cs`); no explicit mapping (dynamic) | None; last write wins |
| **Redis** (`redis` in SyncService; the AppHost resource is `cache`) | SyncService (`IDistributedCache`) | **Nobody** | Key `CatalogApi:nShop.Catalog.Client.Abstractions.Dtos.ProductDto:<productId>`; value = `ProductDto` JSON; no TTL | None (KL-16, KL-18) |
| **PostgreSQL `inventory-db`** | Inventory API | Inventory API | See the next section | Advisory locks + `FOR UPDATE` + CHECK constraints |
| PostgreSQL `catalog-db` | — | — | Wired in the AppHost only; unused (KL-10) | — |

## PostgreSQL `inventory-db` schema

The configurations are in `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Configurations/`, and the
migrations are in `.../Persistence/Migrations/` (5 migrations dated 2026-11-17: InitialInventory,
AddStockMovementReference, AddTransactionalOutbox, AddInventoryOperationIdempotency, AddOutboxQuarantine).

| Table | Key | Indexes / constraints | Tenant filter |
| --- | --- | --- | --- |
| `stock_balances` | `(tenant_id, warehouse_id, variant_id)` | CHECK: on-hand ≥ 0, reserved ≥ 0, reserved ≤ on-hand; `numeric(18,3)` | yes |
| `stock_reservations` | `(tenant_id, id)` | UNIQUE `ux_stock_reservations_tenant_request (tenant_id, reservation_request_id)`; CHECK on quantity | yes |
| `stock_movements` | `id` | `ix_stock_movements_tenant_warehouse_variant_time`, `ix_stock_movements_tenant_reference`; CHECKs on sign and type | yes; immutable in the DbContext |
| `inventory_operation_requests` | composite `(tenant, operation type, idempotency key)` | CHECKs | yes |
| `outbox_messages` | `message_id` (= `EventId`) | `ix_outbox_messages_pending`; CHECK `attempt_count ≥ 0` | **no** (not tenant-scoped) |

Lock keys: `pg_advisory_xact_lock(hashtext(tenantId), hashtext(<key>))`, where `<key>` is `"<wh>:<variant>"` for a
balance, `"<requestId>"` for a reservation request, or `"<Op>:<key:N>"` for an operation. The three key spaces share one
lock namespace, so a hash collision only adds serialization (**Inference**).
