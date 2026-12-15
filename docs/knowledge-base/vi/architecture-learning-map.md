# Architecture Learning Map — Bản đồ học kiến trúc nShop

> **Chủ đề:** Bức tranh tổng thể nShop, business boundaries, data ownership, workflow và giới hạn hiện tại · **Cập nhật:** 2026-12-15 · **Trạng thái:** Source-verified + Decision-recorded; các phần tương lai được đánh dấu **Proposed**.
>
> **Liên kết:** [Bắt đầu tại đây](./README.md) · [Learning roadmap](./learning-roadmap.md) · [AI architecture](../ai/architecture.md) · [AI repository map](../ai/repository-map.md) · [A4 V1 baseline](../A4-3B-3.2-V1-Baseline-and-Authorization-Principle-Contract.md)

## 1. Mục đích của bản đồ này

Trước khi học EventStoreDB, Kafka hay outbox, người học cần trả lời được bốn câu hỏi:

1. nShop gồm những **bounded context** và **deployable process** nào?
2. Mỗi thành phần **sở hữu dữ liệu gì**, chịu trách nhiệm gì và giao tiếp với ai?
3. Các **workflow quan trọng** đi qua những đâu, theo thứ tự nào?
4. Đâu là **implementation hiện tại**, đâu là **một phần**, đâu chỉ là **định hướng tương lai**?

Bản đồ này cố ý không đi sâu vào từng công nghệ; các module 02–12 sẽ đào sâu cơ chế. Nội dung ở đây được xác định từ source/configuration và các quyết định A4 đã ghi nhận; không có service hay guarantee nào được suy diễn thêm.

## 2. Business capabilities: hiện tại, một phần và tương lai

| Năng lực nghiệp vụ | Trạng thái | Bằng chứng / phạm vi |
| --- | --- | --- |
| Quản lý sản phẩm, danh mục, biến thể, giá và publish state (Catalog write) | **Implemented** | `Apis/Catalog/nShop.Catalog.Api`, `Apis/Catalog/nShop.Catalog.Abstractions`; event-sourced aggregates `Product`/`Category`. |
| Tìm sản phẩm theo id và full-text search | **Implemented một phần** | `FindProductById`/`FindCategoryById` đọc MongoDB; `FulltextSearch` dùng Elasticsearch nhưng chỉ query term trên `Name`, chưa filter tenant/published. |
| Đọc danh mục/sản phẩm từ read model | **Implemented một phần** | MongoDB/Elasticsearch read models được SyncService ghi; `FindCategories`/`FindProducts`/`UpdateProductGroups` chưa implement (KL-01). |
| Tồn kho: balance, reserve/release/fulfill, receive/adjust/return/transfer | **Implemented** | `Apis/Inventory/nShop.Inventory.{Api,Application,Domain,Infrastructure}`; PostgreSQL + EF Core, idempotency, outbox. |
| Tenant registration/self-service | **Chưa triển khai** | Không có service/domain nghiệp vụ cho tenant onboarding hoặc tenant management. |
| Custom domain cho từng store | **Chưa triển khai** | `Tenancy.Abstractions` có host-name matcher/resolver nhưng hầu như chưa được nối vào request pipeline; không có storefront routing. |
| Storefront/template store | **Chưa triển khai** | Không có project/domain storefront hoặc template. |
| Customers/Orders | **Chưa triển khai** | Không có `Order`/`Customer` aggregate, service hoặc database; Inventory chỉ giữ stock/reservation, không sở hữu order. |
| Payment methods | **Chưa triển khai** | Không có payment service/provider integration trong repo. |
| Microservices hoàn chỉnh, CI/CD, production deployment | **Future / Proposed** | Repo hiện có 2 bounded contexts và các thư viện dùng chung; chưa có CI, Dockerfile, manifest production. |

**Kết luận quan trọng:** đây là **nền tảng học tập đang tiến hóa**, không phải một sản phẩm SaaS đầy đủ đã production-ready. Các năng lực nghiệp vụ dự kiến (storefront, custom domain, orders, payments, template store) là **bối cảnh định hướng**, không phải hiện trạng để vẽ vào sơ đồ “current architecture”.

## 3. Thành phần, trách nhiệm và dữ liệu sở hữu

| Thành phần / process | Trách nhiệm chính | Dữ liệu sở hữu / ghi | Dữ liệu đọc | Giao tiếp |
| --- | --- | --- | --- | --- |
| **Catalog API** (`Apis/Catalog/nShop.Catalog.Api`) | gRPC command/query API; ghi aggregate event-sourced; host relay EventStoreDB → Kafka | EventStoreDB streams; append domain events | MongoDB `ProductDto`/`CategoryDto`; Elasticsearch `productindexdocument` | gRPC vào; EventStoreDB append; Kafka produce; đọc Mongo/Elasticsearch |
| **Catalog SyncService** (`Apis/Catalog/nShop.Catalog.SyncService`) | Worker tiêu thụ `catalog-projection`; projection fan-out vào 3 store | MongoDB; Elasticsearch; Redis (write-through) | Kafka `catalog-projection` | Kafka consume; Mongo/ES/Redis write; DLQ publish |
| **Inventory API** (`Apis/Inventory/nShop.Inventory.Api`) | gRPC API; JWT/tenant/actor context; operation authorization; host outbox publisher | PostgreSQL `inventory-db` (balances, reservations, movements, idempotency, outbox) | PostgreSQL tables trong cùng DB | gRPC vào; PostgreSQL transaction; Kafka produce `inventory.events` |
| **nShop.AppHost** (`nShop.AppHost`) | Aspire local orchestration cho dev | Không sở hữu business data | Cấu hình resource/container dev | Khởi chạy resource; inject connection strings/env |
| **Shared libraries** | Seedwork, integration event base, stream/event type mappers, telemetry defaults; execution-context abstractions (Inventory dùng `Security.Abstractions`; Catalog dùng `Tenancy.Abstractions`) | Không sở hữu DB | — | Dùng bởi API/worker theo project reference; không tạo bounded context mới |
| **Kafka** (`event-bus`) | Message broker giữa producer/consumer | Topic log (broker) | — | Catalog relay → `catalog`/`catalog-projection`; SyncService consume; Inventory outbox → `inventory.events` |
| **EventStoreDB** (`eventstore`) | Event store bền vững cho Catalog | Streams theo aggregate GUID | — | Catalog API append/read; relay persistent subscriptions trên `$all` |
| **MongoDB / Elasticsearch / Redis** | Read models/search/cache của Catalog | Mongo collections, ES index, Redis keys | — | SyncService ghi; Catalog API đọc Mongo/ES; Redis hiện không có reader |

**Data ownership (Source-verified):**

- Catalog sở hữu write model trong EventStoreDB và read models Mongo/ES/Redis. **Không có dual write trực tiếp từ command handler sang Kafka**: command handler append event; relay đọc lại từ EventStoreDB.
- Inventory sở hữu state trong PostgreSQL. Outbox row nằm **trong cùng transaction** với business change; publisher đọc/claim rows và publish sang Kafka.
- Catalog và Inventory **không gọi nhau** và không consume event của nhau trong repo hiện tại (KL-27). Chúng chỉ chia sẻ thư viện (`nShop.Core`, Kafka bus, Aspire defaults).
- PostgreSQL `catalog-db` và Redis `cache` được AppHost gắn cho Catalog API nhưng Catalog API không dùng; SyncService cần connection string `redis`, trong khi AppHost đặt tên resource là `cache` (KL-18).

## 4. Current architecture map

```mermaid
flowchart LR
  subgraph Client[Client / caller]
    C1[gRPC client]
  end

  subgraph CatalogProcess[Catalog API process]
    G1[CatalogApi gRPC] --> M1[MediatR command handlers]
    M1 --> AGG[Product / Category aggregates]
    M1 --> REPO[EventStoreDBRepository]
    G1 -. query .-> MR[Mongo read readers]
    G1 -. search .-> ESQ[Elasticsearch client]
    RELAY[CatalogEventRelayHostedService<br/>Integration + Projection workers]
  end

  subgraph SyncProcess[Catalog SyncService worker]
    WORK[KafkaPullServiceWorker] --> MH[Concurrent projection handlers]
    MH --> MWR[MongoDB writer]
    MH --> ESWR[Elasticsearch writer]
    MH --> RDS[Redis cache writer]
  end

  subgraph InventoryProcess[Inventory API process]
    G2[InventoryGrpcService + JWT] --> AB[AuthorizationBehavior]
    AB --> IH[MediatR handlers]
    IH --> DBX[(InventoryDbContext<br/>PostgreSQL transaction)]
    OBX[OutboxPublisherBackgroundService]
  end

  subgraph Infra[Local infrastructure managed by AppHost]
    ESDB[(EventStoreDB)]
    K{{Kafka event-bus}}
    PG[(PostgreSQL inventory-db)]
    MDB[(MongoDB catalog-mongo-db)]
    ELS[(Elasticsearch)]
    RED[(Redis cache)]
  end

  C1 -->|gRPC| G1
  C1 -->|gRPC| G2
  REPO -->|append/load| ESDB
  ESDB -->|persistent subscriptions $all| RELAY
  RELAY -->|catalog / catalog-projection| K
  K -->|catalog-projection| WORK
  MWR --> MDB
  ESWR --> ELS
  RDS --> RED
  MR --> MDB
  ESQ --> ELS
  DBX --> PG
  OBX --> PG
  OBX -->|inventory.events| K
```

**Điều cần đọc đúng từ diagram:**

- Mũi tên nét đứt trong Catalog API là **đọc** dữ liệu read model, không phải ghi.
- Catalog relay chạy **trong cùng process** Catalog API; SyncService là worker process riêng và **không được AppHost tự khởi chạy** (KL-18).
- Inventory outbox publisher chạy trong process Inventory API; outbox row được ghi trong transaction DB trước khi publish.
- Kafka chỉ là kênh bất đồng bộ; hiện **không có consumer trong repo** cho topic `catalog` hoặc `inventory.events` (SyncService chỉ consume `catalog-projection`).

### 4.1 Deployment/runtime topology trong môi trường local

```mermaid
flowchart TB
  subgraph DevMachine[Developer machine]
    APPHOST[AppHost orchestrator]
    CATAPI[Catalog API process]
    INVAPI[Inventory API process]
    subgraph Missing[Không được AppHost khởi chạy]
      SYNCSVC[Catalog SyncService]
    end
    subgraph Containers[Aspire-managed containers]
      PG[(PostgreSQL<br/>catalog-db-server)]
      ESDB[(EventStoreDB<br/>23.10.1 insecure)]
      KAFKA[(Kafka + Kafka UI)]
      ELS[(Elasticsearch)]
      MONGO[(MongoDB)]
      REDIS[(Redis cache)]
    end
  end

  APPHOST --> CATAPI
  APPHOST --> INVAPI
  APPHOST -. không start .-> SYNCSVC
  CATAPI -. injected but unused .-> PG
  CATAPI --> ESDB
  CATAPI --> KAFKA
  CATAPI --> ELS
  CATAPI --> MONGO
  CATAPI -. injected but unused .-> REDIS
  INVAPI --> PG
  INVAPI --> KAFKA
  SYNCSVC -. manually run .-> KAFKA
  SYNCSVC -. manually run .-> MONGO
  SYNCSVC -. manually run .-> ELS
  SYNCSVC -. manual config .-> REDIS
```

**Caveat:** `SyncService` cần các connection string `event-bus`, `catalog-mongo-db`, `elasticsearch`, `redis`; AppHost đặt Redis là `cache` và không tự start SyncService. Đây là giới hạn local orchestration, không phải deployment production.

## 5. End-to-end workflows

### 5.1 Workflow Catalog write → read model (CreateProduct)

```mermaid
sequenceDiagram
  autonumber
  participant C as gRPC client
  participant API as CatalogApi
  participant H as CreateProductCommandHandler
  participant A as Product aggregate
  participant ES as EventStoreDB
  participant R as Catalog relays
  participant K as Kafka
  participant S as SyncService
  participant M as MongoDB / Elasticsearch / Redis
  participant Q as CatalogApi query path

  C->>API: CreateProduct(request)
  API->>API: parse GUID + tạo command
  API->>H: MediatR Send(command)
  H->>A: Product.Create(...)
  A-->>H: Product + ProductCreatedEvent
  H->>ES: AddAsync(id, aggregate) append stream
  ES-->>H: next expected revision
  H-->>API: Result.Success(productId)
  API-->>C: GrpcCreateProductResponse
  ES-->>R: persistent subscription $all event
  R->>K: produce projection event (key=streamId, headers)
  K-->>S: consume catalog-projection
  S->>M: insert ProductDto / index ES / set Redis
  S-->>K: commit offset after handlers
  C->>API: FindProductById(productId)
  API->>M: read ProductDto
  API-->>C: NotFound nếu chưa projection xong, hoặc ProductDto nếu đã có
  Note over API,M: Read-your-write là eventual consistency, không có guarantee đồng bộ tức thời.
```

**Điểm then chốt:**

- Transaction boundary của Catalog write là **single stream append**; handler không publish Kafka trực tiếp.
- Read path sau khi ghi có thể trả `NotFound`/dữ liệu cũ vì projection bất đồng bộ; `ProjectionRevision` chỉ được dùng thực sự ở root creation, không bảo vệ update (KL-13).
- Các lỗi hiện đã biết: `ProductUpdatedEvent` bị route như create trong Mongo handler → `InvalidDataException` → DLQ (KL-11); partial failure giữa 3 store (KL-14); Redis write-through lossy (KL-34).

### 5.2 Workflow Inventory ReserveStock

```mermaid
sequenceDiagram
  autonumber
  participant C as gRPC client có JWT
  participant API as InventoryGrpcService
  participant AUTH as JWT + AuthorizationBehavior
  participant H as ReserveStockCommandHandler
  participant R as Repositories
  participant DB as PostgreSQL transaction
  participant OB as OutboxPublisher

  C->>API: ReserveStock(request, metadata Authorization)
  API->>AUTH: xác thực + map operation permission
  AUTH->>AUTH: exact Actor + Tenant + Permission, fail closed
  AUTH-->>API: allowed / denied / unavailable
  API->>H: Send(ReserveStockCommand)
  H->>H: validate tenant, quantity, requestId
  H->>DB: BEGIN
  H->>R: AcquireRequestLock(tenant, requestId)
  R->>DB: pg_advisory_xact_lock(...)
  H->>R: find reservation by (tenant, requestId)
  alt đã tồn tại và cùng payload
    H-->>API: Success(existing reservation)
    Note over H,DB: transaction không commit business change mới, dispose rollback
  else requestId trùng nhưng payload khác
    H-->>API: IdempotencyConflict
  else request mới
    H->>R: AcquireLock(tenant, wh, variant)
    H->>R: SELECT balance FOR UPDATE
    H->>H: balance.Reserve(qty), tạo StockReservation
    H->>R: update balance, insert reservation, insert outbox
    H->>DB: SaveChanges + COMMIT
    H-->>API: Success(reservation)
  end
  opt background publisher
    OB->>DB: claim outbox row SKIP LOCKED + lease
    OB->>K: publish inventory.events
    OB->>DB: mark published / retry / quarantine
  end
```

**Điểm then chốt:**

- Authorization chạy **trước** handler/transaction nhờ outermost MediatR `AuthorizationBehavior`; tenant chỉ lấy từ validated `tenant_id` claim.
- Khóa được acquire theo thứ tự để tránh deadlock: request lock → balance lock → row lock; transfer khóa hai balance theo GUID order.
- Reserve/Release/Fulfill có effect idempotent theo state machine; Release/Fulfill không có idempotency key nên response khi retry có thể là `FailedPrecondition` (KL-22).
- Outbox đảm bảo business state + event record commit nguyên tử trong PostgreSQL; publish là at-least-once, có thể duplicate qua các cửa sổ crash/ack loss/lease reclaim/producer retry/cancel (xem Module 06).

### 5.3 Workflow lỗi tiêu biểu: duplicate / consumer failure

```mermaid
flowchart TD
  A[Event được publish lên Kafka] --> B{Consumer nhận message}
  B --> C[Parse headers + event type]
  C -->|Permanent failure| D[DLQ envelope + commit source offset]
  C -->|Retryable/Unclassified| E[Retry trong budget]
  E -->|thành công| F[Commit offset]
  E -->|hết attempt| D
  D --> G[Không có DLQ consumer/replay tool trong repo]
  A --> H[Có thể redeliver / duplicate do at-least-once]
  H --> I[Projection handlers chạy lại]
  I --> J[Root creation idempotent một phần, update không có revision guard đầy đủ]
```

Workflow này được giải thích sâu trong Modules 03, 04 và 06; không lặp lại chi tiết ở đây.

## 6. Cross-cutting concerns và giới hạn hiện tại

| Trục | Catalog hiện tại | Inventory hiện tại | Hệ quả / nơi học |
| --- | --- | --- | --- |
| **Security & tenancy** | Không có authentication/authorization; tenant lấy từ request body ở create; update/read không kiểm tra tenant; search không filter tenant/published (KL-03, KL-44) | JWT bearer, strict `tenant_id` + `actor_kind` + subject claims; A4-4B operation permissions cho 9 RPC; fail closed; Production auth bị chặn bởi AD-07/11/14/15 | Module 08; A4 baseline/register |
| **Consistency** | Event store append optimistic revision; read models eventual; projection không có revision guard đầy đủ (KL-13) | PostgreSQL transaction + pessimistic locks + idempotency/outbox; at-least-once publish | Modules 02, 04, 05, 06 |
| **Reliability** | Relay retry/park, timeout mismatch KL-39; SyncService retry/DLQ, single sequential loop (KL-19); no DLQ replay tool | Outbox retry/quarantine/lease fencing; no requeue tool; old rows never deleted (KL-37) | Modules 03, 06, 10 |
| **Messaging** | Relay phát `catalog` (integration) và `catalog-projection`; không có consumer in-repo cho `catalog` | Outbox phát `inventory.events`; không có consumer in-repo | Module 03; `ai/messaging-map.md` |
| **Observability** | Defaults OTel cho web; không có trace propagation qua EventStoreDB/Kafka; relay không có metrics/parked event metrics | OTel defaults; outbox metrics; gauges freeze khi batch throw (KL-47); health check chỉ `self` (KL-48) | Module 10 |
| **Testing** | Testcontainers KurrentDB cho một số test; non-Docker fakes; harness cho projection/consumer | UnitTests fake/in-memory; IntegrationTests PostgreSQL Testcontainers; RealJwt tests; harness cho outbox/observability | Module 11; `ai/build-test-run.md` |
| **A4 decisions** | Không thuộc A4 baseline (A4 tập trung Inventory) | D-01 existing approved; phần lớn D-02–D-22 còn Pending/Proposed/Deferred; Production blockers AD-07/11/14/15 chưa giải quyết | Module 08; không được tự thay đổi trạng thái |
| **Production gaps** | Không auth, SyncService không được AppHost start, indexing/retention chưa có, `KL-11` defect dữ liệu | Chưa có Trusted resolver/grant governance/revocation/audit, chưa auto-migrate schema, chưa retention, chưa consumer | Modules 08, 09, 10, 12; `ai/known-limitations.md` |

## 7. Hiện tại so với tương lai

| Lớp | Hiện tại trong repo | Một phần / có nền tảng | Định hướng tương lai — **Proposed**, chưa implement |
| --- | --- | --- | --- |
| **Bounded contexts** | Catalog, Inventory | Tenancy abstractions để dùng dở; shared kernel/thư viện | Storefront, Template store, Orders, Customers, Payments; tách service theo business capability khi có lý do |
| **Giao tiếp** | gRPC cho API; Kafka cho async | Catalog relay + Inventory outbox | API gateway/BFF, service-to-service auth/delegation, event consumers, schema governance |
| **Dữ liệu** | EventStoreDB + read models; PostgreSQL Inventory | Redis cache chưa dùng; `catalog-db` chưa dùng | Database-per-service thực sự, retention/archival, projection rebuild/replay tooling, index/migration strategy |
| **Tenancy & security** | Inventory JWT/tenant/authorization cơ bản đã triển khai; Catalog chưa có | Operation permission A4-4B; các quyết định resource-level còn pending | Trusted authority, grant governance, revocation, durable audit, tenant onboarding/custom domain/storefront policy |
| **Reliability** | Outbox + relay; retry/DLQ/quarantine | Harness/verification, failure playbooks | DLQ replay tooling, async trace propagation, outbox retention, load/partition sizing, backpressure, multi-replica verification |
| **Operations** | Aspire local; OTel defaults | Metrics/logs/health cơ bản | CI/CD, deployment topology, secrets/identity production, SLO/alerting, capacity planning |
| **Kiến trúc tổng thể** | Modular hai bounded contexts, nhiều thư viện chung; không ép microservices | Có thể tiến hóa modular monolith → services theo bounded context | Microservices theo business capability; không mặc định coi microservices là mục tiêu bắt buộc |

```mermaid
flowchart LR
  subgraph Current[Hiện tại — Source-verified]
    CAT[Catalog API + relay]
    SYNC[Catalog SyncService]
    INV[Inventory API + outbox]
    ES[(EventStoreDB)]
    K[(Kafka)]
    PG[(PostgreSQL)]
    READ[(MongoDB / Elasticsearch / Redis)]
  end

  subgraph Future[Định hướng tương lai — Proposed, chưa implement]
    GW[API Gateway / BFF?]
    TEN[Tenant & Storefront / Template?]
    ORD[Orders / Customers / Payments?]
    AUTHZ[Trusted Identity / Authorization / Audit?]
    OBS[CI/CD / Observability / SLO?]
  end

  CAT <--> ES
  CAT <--> K
  K <--> SYNC
  SYNC <--> READ
  INV <--> PG
  INV <--> K
  CAT -. định hướng tích hợp .-> GW
  INV -. định hướng tích hợp .-> GW
  GW -. cần năng lực mới .-> TEN
  GW -. cần năng lực mới .-> ORD
  AUTHZ -. cần quyết định/chứng minh .-> CAT
  AUTHZ -. cần quyết định/chứng minh .-> INV
  Current -. cần bổ sung vận hành production .-> OBS
```

**Quy tắc đọc diagram:** mọi thành phần trong `Future` là Proposed/Unknown, không phải dependency hiện tại của nShop. Không dùng diagram này để nói rằng Orders/Payments/Storefront đã tồn tại.

## 8. Technology → problem map

| Công nghệ / cơ chế | Vấn đề chính nó giải quyết | Vai trò trong nShop | Module |
| --- | --- | --- | --- |
| Event Sourcing + EventStoreDB | Lưu chuỗi fact bất biến, audit/replay, optimistic concurrency theo stream revision | Catalog write model; `Product`/`Category` streams; persistent subscription relay | 02 |
| CQRS + projections | Tách write model khỏi read model, tối ưu đọc theo nhu cầu | Catalog API docs Mongo/ES; SyncService cập nhật read models | 02, 04, 09 |
| Kafka | Truyền message bất đồng bộ, phân tán producer/consumer, buffer và replay theo offset | Relay phát `catalog`/`catalog-projection`; SyncService consume; Inventory phát `inventory.events` | 03 |
| Transactional Outbox | Tránh dual-write giữa DB transaction và message broker | Inventory ghi business state + outbox trong cùng transaction; publisher gửi Kafka | 06 |
| MediatR + handler pipeline | Tách command/query, cross-cutting behavior | Catalog command handlers; Inventory handlers + outermost authorization behavior | 05, 07, 08 |
| EF Core + PostgreSQL | Relational state, transaction, constraint, query | Inventory schema, locks, idempotency, outbox; migrations | 05, 09 |
| gRPC + Protobuf | Contract-based RPC, HTTP/2, typed generated code | Catalog/Inventory APIs và typed clients | 07 |
| JWT/OIDC + claims | Authentication, tenant/actor identity | Inventory JWT bearer + strict tenant/actor claims; production authority còn thiếu | 08 |
| Multi-tenancy + authorization | Cô lập dữ liệu và kiểm soát thao tác giữa tenant/actor | Inventory claim-derived tenant, EF filters, A4-4B operation permissions, fail-closed | 08 |
| MongoDB | Document read model linh hoạt | Catalog read model `ProductDto`/`CategoryDto` | 09 |
| Elasticsearch | Search/index | Catalog `FulltextSearch` (hiện chỉ term query trên Name) | 09 |
| Redis distributed cache | Cache/read nhanh | SyncService write-through; hiện không có reader | 09 |
| OpenTelemetry / Aspire | Telemetry, service discovery, local orchestration | Defaults cho web/worker; local resources; metrics/logs/health | 10 |
| xUnit / Testcontainers / fakes/harness | Kiểm chứng hành vi, tái hiện lỗi, đo mức độ tin cậy | Unit, integration, non-Docker fakes, in-process harnesses | 11 |
| Kiến trúc & system design | Chọn boundary, consistency, deployment, trade-off | So sánh ES/CQRS vs layered state; modular → service evolution; debt/design reasoning | 12 |

## 9. Câu hỏi kiểm tra bản đồ kiến trúc

1. **Hiểu:** Giải thích trong 2 phút luồng từ `CreateProduct` gRPC đến lúc `FindProductById` đọc được dữ liệu; chỉ rõ đâu là sync, đâu là async.
2. **Phân tích:** Nếu `Catalog.SyncService` dừng, API nào bị ảnh hưởng, API nào vẫn ghi được? Tại sao?
3. **Thiết kế:** Thiết kế một read model mới cho “danh sách sản phẩm theo tenant và category” dựa trên event hiện có; nêu event cần thêm, projection consumer, idempotency và failure handling.
4. **Chuyển giao:** Giả sử thêm bounded context `Orders` cần reserve stock từ Inventory. Vẽ communication flow, chọn sync/async, nêu idempotency, tenant authorization, failure/compensation và điều kiện production.

Xem đáp án mẫu và rubric trong [`learning-roadmap.md`](./learning-roadmap.md), [`modules/12-system-design-trade-offs-va-tien-hoa.md`](./modules/12-system-design-trade-offs-va-tien-hoa.md) và ghi kết quả vào [`progress-and-mastery.md`](./progress-and-mastery.md).
