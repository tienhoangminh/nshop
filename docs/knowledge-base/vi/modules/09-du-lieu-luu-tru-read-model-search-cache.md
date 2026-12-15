# Module 09 — Dữ liệu, lưu trữ, read model, search và cache

> **Mức:** L1 — Core · **Trạng thái:** Source-verified · **Cập nhật:** 2026-12-15
>
> **Mandatory prerequisites:** [M02 — Event Sourcing](./02-event-sourcing-cqrs-eventstoredb.md), [M04 — Projection](./04-projection-idempotency-va-nhat-quan-read-model.md)
>
> **Recommended background:** [M05 — Giao dịch](./05-giao-dich-dong-thoi-va-idempotent-api.md), [M06 — Outbox](./06-transactional-outbox-va-phat-hanh-tin-cay.md); kiến thức SQL index/query, NoSQL cơ bản
>
> **Liên kết:** [AI data-stores](../../ai/data-stores.md) · [AI configuration-map](../../ai/configuration-map.md) · [Dossier tiếng Anh: Topic 05](../../learning/05-transactional-outbox.md) · [Topic 04](../../learning/04-event-sourcing-and-cqrs.md)

## 1. Mục tiêu học tập

1. Lập bản đồ dữ liệu: store nào phục vụ bounded context nào, ai ghi/đọc, consistency nào.
2. Giải thích schema/constraint/index của PostgreSQL Inventory và hệ quả với concurrency/invariant.
3. Giải thích Mongo document read model, Elasticsearch index/query, Redis cache và giới hạn từng store.
4. Phân tích data lifecycle: tạo, cập nhật, projection, retention, migration, replay.
5. Nhận diện schema/consistency gaps: migration không auto, index thiếu, state mismatch, Redis không reader, event schema evolution.

## 2. Data ownership map

```mermaid
flowchart TB
  subgraph CatalogStore[Catalog bounded context stores]
    ES[(EventStoreDB<br/>streams = aggregate GUID<br/>event type CLR FullName)]
    MDB[(MongoDB database Catalog<br/>ProductDto / CategoryDto)]
    ELS[(Elasticsearch<br/>productindexdocument)]
    RED[(Redis<br/>ProductDto JSON cache)]
  end
  subgraph InventoryStore[Inventory bounded context store]
    PG[(PostgreSQL inventory-db<br/>balances, reservations, movements,<br/>operation records, outbox)]
  end
  CAP[Catalog API writes] --> ES
  ES --> SYNC[Catalog SyncService projection]
  SYNC --> MDB
  SYNC --> ELS
  SYNC --> RED
  APIQ[Catalog API reads] --> MDB
  APIQ --> ELS
  INV[Inventory API transaction] --> PG
  PUB[Outbox publisher] --> PG
```

**Không có shared writable database giữa Catalog và Inventory.** Không có database nguồn cho Orders/Customers/Payments/Storefront vì các domain đó chưa implement. `catalog-db` PostgreSQL và `cache` Redis được AppHost gắn cho Catalog API nhưng không được dùng (KL-10); SyncService cần connection string `redis` trong khi AppHost đặt tên resource là `cache` (KL-18).

## 3. PostgreSQL `inventory-db`

### 3.1 Schema và invariant

```mermaid
erDiagram
  STOCK_BALANCES {
    uuid tenant_id PK
    uuid warehouse_id PK
    uuid variant_id PK
    numeric on_hand_quantity
    numeric reserved_quantity
  }
  STOCK_RESERVATIONS {
    uuid tenant_id PK
    uuid id PK
    uuid reservation_request_id
    uuid warehouse_id
    uuid variant_id
    numeric quantity
    string status
  }
  STOCK_MOVEMENTS {
    uuid id PK
    uuid tenant_id
    uuid warehouse_id
    uuid variant_id
    string type
    numeric quantity_change
    uuid reference_id
  }
  INVENTORY_OPERATION_REQUESTS {
    uuid tenant_id PK
    string operation_type PK
    uuid idempotency_key PK
    string fingerprint
    string result_data
  }
  OUTBOX_MESSAGES {
    uuid message_id PK
    string event_type
    string payload
    timestamp created_at
    timestamp published_at
    int attempt_count
    timestamp next_attempt_at
    timestamp dead_lettered_at
    uuid lease_id
    timestamp lease_until
  }
```

**Ghi chú Source-verified:**

- `stock_balances`: composite key `(tenant_id, warehouse_id, variant_id)`; CHECK on-hand ≥ 0, reserved ≥ 0, reserved ≤ on-hand; numeric(18,3).
- `stock_reservations`: unique `(tenant_id, reservation_request_id)`; state guard `Reserved → Released/Fulfilled`; check quantity > 0.
- `stock_movements`: append-only/immutable; sign theo movement type; reference required; index theo tenant/warehouse/variant/time và tenant/reference.
- `inventory_operation_requests`: composite key `(tenant_id, operation_type, idempotency_key)` lưu fingerprint + result snapshot cho replay.
- `outbox_messages`: `message_id = EventId`; index `ix_outbox_messages_pending`; không có tenant filter; publisher claim batch 1, lease 60s.
- Migrations hiện có cho InitialInventory, AddStockMovementReference, AddTransactionalOutbox, AddInventoryOperationIdempotency, AddOutboxQuarantine; **không auto-migrate** ở startup (KL-31).

### 3.2 Index, lock và query

- Row lock/advisory lock không phải index nhưng cần index cho predicate tenant/warehouse/variant, request id/key, movements time.
- Outbox query pending/lease dùng partial-ish index `ix_outbox_messages_pending`; metrics aggregate toàn table mỗi batch có thể chậm khi table lớn (KL-37; performance là Inference chưa đo).
- Retention hiện không có job xóa published outbox rows/idempotency records → tăng chi phí DB/vận hành; cần thiết kế retention/archival khi production.

## 4. MongoDB read model (Catalog)

- Database `Catalog`, collections `ProductDto`/`CategoryDto` (`_id` = `Id`); reader `FindByIdAsync` chỉ query theo Id — không filter tenant/published (KL-03).
- `ProjectionRevision` default -1 (legacy) và `LastEventId` tồn tại nhưng update không dùng revision guard; root creation mới classify duplicate/stale/legacy/integrity.
- Không có index creation tường minh trong repo (**Source-verified**); production cần index theo tenant/category/slug/state/query pattern và TTL/retention nếu cần.
- Update bug KL-11: `ProductUpdatedEvent` bị route vào create; `InvalidDataException` Permanent → DLQ; Mongo không cập nhật trong khi ES/Redis có thể cập nhật.
- Variant/dimension `ModifiedCount==0` → `SyncHandlerException` → retry/DLQ (KL-15); missing root document inconsistent giữa `$set` và `$addToSet` (KL-36).

## 5. Elasticsearch search

- Index `productindexdocument` (lowercase), document `{Id, TenantId, Name, Slug, Description}`; mapping dynamic, không explicit mapping.
- `FulltextSearch` hiện dùng case-insensitive **term** query trên `Name`, phân trang From/Size; không filter tenant/published; không phải phân tích full-text thực sự (KL-08/KL-03).
- Sync handler hiện dùng index API cho cả create/update (update branch unreachable, KL-12); update là full replace/eventual; không revision guard.
- Production cần mapping/index strategy, query/filter theo tenant/state, synonym/analyzer nếu cần, reindex/alias/versioning và backup/restore.

## 6. Redis cache

- SyncService ghi `IDistributedCache` key `CatalogApi:<ProductDto FullName>:<id>` (không TTL); **không có reader** trong repo (KL-10).
- Write-through mapping từ create/update event đơn lẻ tạo `ProductDto` lossy (`State=Draft`, không variants, revision -1) (KL-34); các event khác xóa key; `ProductDeletedEvent` ghi empty array thay vì xóa (latent KL-16).
- Redis ở SyncService cấu hình `redis` nhưng AppHost resource là `cache` → local mismatch (KL-18).
- Bài học: cache là read optimization có consistency invalidation/TTL/observability cost; không nên bật cache khi chưa có reader/contract rõ.

## 7. Data lifecycle, consistency và schema evolution

```mermaid
flowchart LR
  CMD[Command] --> EV[EventStoreDB append]
  EV --> PROJ[Projection async]
  PROJ --> READ[(Mongo/ES/Redis)]
  READ --> Q[Query]
  READ -. defect/retry/DLQ .-> GAP[Read model gap/divergence]
  EV -. rename/move .-> EVO[Event schema evolution risk]
  CMD2[Inventory transaction] --> PG[(PostgreSQL state + outbox)]
  PG --> OUT[Outbox publisher]
  OUT --> K[Kafka]
```

- **Eventual consistency:** Catalog read model luôn có độ trễ; không guarantee read-your-write. Cần UI/client biết `NotFound` có thể là chưa projected (KL-18) hoặc lỗi projection (KL-11).
- **Schema evolution:** event type CLR `FullName` + JSON persisted; rename/move/property change có thể phá replay/relay/projection (KL-05/41); không có schema registry/versioning cho Catalog domain events. Protobuf contract có field number; Postgres migration có version file; Mongo/ES schema implicit/dynamic.
- **Rebuild/replay:** EventStoreDB event stream là nguồn có thể replay; nhưng chưa có tooling hoàn chỉnh để rebuild Mongo/ES/Redis an toàn, chưa xử lý update bugs/partial failures. Cần thiết kế migration/reindex/replay có kiểm soát.
- **Retention:** Mongo/ES/Redis/outbox/operation records chưa có retention/archival; cần chính sách theo compliance/cost.

## 8. So sánh lựa chọn lưu trữ

| Store | Phù hợp | Không phù hợp / chi phí |
| --- | --- | --- |
| EventStoreDB | Event sourcing, stream revision, replay, audit | Query đa dạng/read model phức tạp; vận hành event store; event evolution |
| PostgreSQL | Strong transaction, constraint, join/query, invariant | Scale write ngang/shared-nothing; schema migration; lock contention |
| MongoDB | Flexible document read model, query theo id/field | Transaction đa document phức tạp; index/consistency phải tự quản; duplicate/idempotency |
| Elasticsearch | Search/filter/aggregation, index scale | Eventual search index, mapping/analyzer, reindex/ops; không phải source of truth |
| Redis | Cache/read nhanh, TTL, distributed cache | Không durable/authoritative; invalidation/consistency; nShop hiện chưa dùng reader |

## 9. Bài tập và rubric

### Level 1 — Hiểu

1. Vì sao nShop dùng nhiều store khác nhau? Mỗi store giải quyết vấn đề gì và đánh đổi gì?
2. Giải thích khác nhau giữa event store, read model document, search index và cache.
3. Nêu 3 invariant được PostgreSQL constraint bảo vệ trong Inventory.

### Level 2 — Phân tích

1. Trace một Product update đi qua EventStoreDB → Mongo/ES/Redis; chỉ ra store nào nhận đúng/sai/lệch và tại sao (dùng KL-11/13/14/16/34).
2. Với schema PostgreSQL, giải thích cách composite key/unique index/tenant filter phối hợp; nêu một query/write nếu quên tenant predicate hoặc dùng `ExecuteUpdate` có thể gây rủi ro gì.
3. Nêu các hậu quả khi không có retention: outbox rows, operation records, events, read models, cache TTL.

### Level 3 — Thiết kế

1. Thiết kế read model MongoDB cho “products by tenant + category + state” chịu duplicate/out-of-order; nêu schema, indexes, revision guard/inbox, migration/backfill, test.
2. Thiết kế search index Elasticsearch đầy đủ tenant/published filter và full-text query; nêu mapping/analyzer/reindex alias và consistency khi projection lỗi.
3. Thiết kế retention/archival cho outbox + idempotency records + read models mà không phá replay/idempotency; nêu metric/alert.

### Level 4 — Chuyển giao

1. Một hệ thống có 1M tenant, đọc nhiều hơn ghi 100:1, cần search + reporting. Thiết kế data architecture: shared Postgres vs database-per-tenant vs read models/search, chọn lưu trữ cho từng nhu cầu, nêu partition/sharding/index/consistency.
2. Thiết kế cách migrate event schema/read model khi đổi field bắt buộc mà không downtime; so sánh expand-contract, dual-write/read model version, shadow read, replay.

### Rubric

Dùng rubric chung [Learning roadmap §5](../learning-roadmap.md). Điểm tối thiểu: Level 1 giải thích đúng store roles/trade-offs; Level 2 nêu đúng limitation/gap và constraint/index; Level 3 có schema/index/migration/recovery; Level 4 so sánh được data architecture theo tenant scale.

## 10. Tự kiểm tra nhanh

- [ ] Tôi vẽ được data ownership map của Catalog và Inventory.
- [ ] Tôi giải thích được schema/constraint/index chính của Inventory.
- [ ] Tôi biết Mongo/ES/Redis trong nShop đang chứa gì và ai đọc.
- [ ] Tôi nêu được 3 consistency/evolution/retention risks.
- [ ] Tôi đã ghi kết quả bài tập vào [`progress-and-mastery.md`](../progress-and-mastery.md).
