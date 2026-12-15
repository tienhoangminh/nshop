# Module 01 — Hệ thống nShop và kiến trúc tổng thể

> **Mức:** L1 — Core · **Trạng thái:** Source-verified + Decision-recorded; các phần tương lai là Proposed · **Cập nhật:** 2026-12-15
>
> **Mandatory prerequisites:** Không có
>
> **Recommended background:** C#/.NET cơ bản, HTTP/gRPC, SQL, Docker ở mức sử dụng
>
> **Liên kết:** [Architecture Learning Map](../architecture-learning-map.md) · [Learning roadmap](../learning-roadmap.md) · [Dossier tiếng Anh: Topic 08](../../learning/08-architecture-styles-compared.md) · [AI architecture](../../ai/architecture.md) · [AI repository map](../../ai/repository-map.md)

## 1. Mục tiêu học tập

Sau module này, người học có thể:

1. Mô tả nShop gồm hai bounded context độc lập **Catalog** và **Inventory**, mỗi context có style lưu trữ và consistency khác nhau.
2. Phân biệt **deployable process**, **library**, **infrastructure resource** và **business capability**.
3. Chỉ ra thành phần nào sở hữu dữ liệu nào, ai đọc/ghi, và đường giao tiếp đồng bộ/bất đồng bộ.
4. Phân biệt rõ **hiện tại**, **một phần**, **định hướng tương lai** và **chưa triển khai**.
5. Trình bày được hai workflow xương sống: Catalog write → projection → read; Inventory ReserveStock → outbox → Kafka.

## 2. Mental model: nShop là gì?

nShop là backend thương mại điện tử .NET 8 gồm hai bounded context được thiết kế có chủ đích theo hai style khác nhau để học:

- **Catalog** — event sourcing + CQRS. Write model là chuỗi event trong EventStoreDB; read model nằm ở MongoDB, Elasticsearch, Redis được cập nhật bất đồng bộ qua Kafka.
- **Inventory** — Clean Architecture + relational state trong PostgreSQL. Mỗi command chạy trong một transaction có khóa bi quan, idempotency record và transactional outbox; outbox publisher đẩy event sang Kafka.

Hai context **không gọi nhau** và không consume event của nhau trong repo hiện tại. Chúng chỉ dùng chung thư viện hạ tầng (`nShop.Core`, Kafka bus, Aspire defaults, security abstractions). Đây là điểm quan trọng: nShop hiện là hai hệ thống độc lập đặt cạnh nhau để học, **chưa phải** một luồng nghiệp vụ hoàn chỉnh kiểu Catalog + Inventory + Orders + Payments.

### Bức tranh hiện tại

```mermaid
flowchart LR
  subgraph Clients[Callers]
    C[gRPC clients]
  end

  subgraph CatalogBC[Catalog bounded context]
    CAT[Catalog API process<br/>gRPC + command handlers + relay]
    SYNC[Catalog SyncService worker]
    ES[(EventStoreDB)]
    RM[(MongoDB / Elasticsearch / Redis)]
  end

  subgraph InventoryBC[Inventory bounded context]
    INV[Inventory API process<br/>gRPC + JWT + handlers + outbox publisher]
    PG[(PostgreSQL inventory-db)]
  end

  subgraph Shared[Infrastructure dùng chung]
    K[(Kafka event-bus)]
    L[Shared libraries: Core, Kafka bus, Aspire defaults]
  end

  C -->|gRPC| CAT
  C -->|gRPC + JWT| INV
  CAT -->|append/read| ES
  ES -->|relay đọc $all| CAT
  CAT -->|catalog & catalog-projection| K
  K -->|catalog-projection| SYNC
  SYNC --> RM
  INV -->|transaction + outbox| PG
  PG -->|outbox publisher| K
  INV -. uses .-> L
  CAT -. uses .-> L
```

**Cách đọc:**

- Mũi tên `CAT --> ES` và `ES --> CAT` là write/load stream và persistent subscription relay trong cùng process Catalog API.
- SyncService là process riêng, hiện **không được AppHost khởi chạy tự động** (KL-18); do đó khi chạy local theo AppHost, read model Catalog có thể trống.
- Inventory ghi PostgreSQL rồi outbox publisher đọc bảng outbox trong cùng database để publish; không ghi trực tiếp Kafka trong handler.

## 3. Phân biệt các loại thành phần

| Loại | Ví dụ trong nShop | Ý nghĩa khi thiết kế |
| --- | --- | --- |
| **Bounded context / domain** | Catalog, Inventory | Sở hữu ngôn ngữ, invariant và dữ liệu riêng; không chia sẻ write database |
| **Deployable process** | `Catalog.Api`, `Catalog.SyncService`, `Inventory.Api` | Có entry point, cấu hình, vòng đời riêng; có thể scale/deploy độc lập |
| **Library dùng chung / abstraction theo project** | `nShop.Core`, `Infrastructure.*`; `Security.Abstractions` (Inventory dùng), `Tenancy.Abstractions` (Catalog dùng) | Chứa contract/seedwork/hạ tầng dùng lại, không sở hữu business state; không phải mọi abstraction được cả hai context tham chiếu |
| **Infrastructure resource** | EventStoreDB, Kafka, PostgreSQL, MongoDB, Elasticsearch, Redis | Hạ tầng lưu trữ/truyền tin; local được Aspire quản lý |
| **Business capability chưa có** | Tenant onboarding, storefront, custom domain, orders, payments | Không được vẽ như thành phần hiện tại; chỉ nêu như định hướng |

### Dependency boundary

```mermaid
flowchart TB
  subgraph CatalogStyle[Catalog — tổ chức theo technical role]
    CAPI[Catalog.Api] --> CABS[Catalog.Abstractions<br/>aggregates + events]
    CAPI --> CREPO[Infrastructure.EventStore.EventStoreDB]
    CAPI --> CREAD[Catalog.ReadModels.MongoDb]
    CAPI --> CPUB[Catalog.Api.Publishing relay]
    CSYNC[Catalog.SyncService] --> CPULL[Infrastructure.KafkaPullService]
    CSYNC --> CSM[Catalog.SyncService.MongoDb]
  end

  subgraph InventoryStyle[Inventory — Clean Architecture]
    IAPI[Inventory.Api] --> IAPP[Inventory.Application]
    IAPI --> IINF[Inventory.Infrastructure]
    IINF --> IAPP
    IINF --> IDOM[Inventory.Domain<br/>no references]
    IAPP --> IDOM
    IAPP --> ISEC[Security.Abstractions]
    IAPP --> ICORE[nShop.Core]
  end
```

**Quan sát Source-verified:**

- `Inventory.Domain` không tham chiếu project/package nào.
- `Inventory.Application` tham chiếu `nShop.Core`, `nShop.Security.Abstractions`, `Inventory.Domain` và package MediatR; authorization policy và handlers nằm trong Inventory, còn `Security.Abstractions` cung cấp execution-context primitives.
- `Catalog.Client` tham chiếu `Catalog.Api`, `Inventory.Client` tham chiếu `Inventory.Api` (layering coupling, KL-30); đây là điểm cần phản biện khi thiết kế client library.
- Catalog và Inventory không tham chiếu project của nhau; chúng dùng chung `nShop.Core`, Kafka bus, Aspire defaults. `Security.Abstractions` được `Inventory.Application` tham chiếu; Catalog dùng `Tenancy.Abstractions` (các resolver hầu như chưa nối vào flow). Không nên nói `Security.Abstractions` là thư viện dùng chung của cả hai context.

## 4. Data ownership và consistency

| Dữ liệu | Chủ sở hữu / ghi | Đọc | Consistency / kiểm soát |
| --- | --- | --- | --- |
| Catalog domain events | Catalog API → EventStoreDB | Catalog API load aggregate; relay đọc `$all` | Append theo stream với expected revision (optimistic concurrency) |
| Catalog read model Mongo | SyncService | Catalog API (`FindById`) | Eventual; root creation có idempotency một phần; update không có revision guard đầy đủ |
| Catalog search index ES | SyncService | Catalog API `FulltextSearch` | Eventual; không mapping tường minh; hiện query term trên `Name`, thiếu filter tenant/published |
| Catalog cache Redis | SyncService | Hiện không có reader | Eventual; write-through lossy; không TTL |
| Inventory balances/reservations/movements | Inventory API → PostgreSQL | Inventory API | Transaction + khóa bi quan/advisory lock + constraint; optimistic revision chỉ ở Catalog stream |
| Inventory idempotency records | Inventory API → PostgreSQL | Inventory handlers | Composite key tenant + operation + key; fingerprint payload |
| Inventory outbox | Inventory API → PostgreSQL | Outbox publisher | Cùng transaction với business state; publish at-least-once |
| Kafka topics | Broker giữ log message | SyncService (`catalog-projection`); chưa có consumer cho `catalog`/`inventory.events` | At-least-once; ordering phụ thuộc key/partition và behavior retry |

**Nguyên tắc:** không có shared database ghi chung giữa hai bounded context; không có distributed transaction/2PC giữa EventStoreDB/PostgreSQL/Kafka. Consistency đạt được bằng local transaction + outbox/relay + idempotency/consumer handling, với các gap đã ghi trong KL registry.

## 5. Current vs partial vs proposed

| Nhóm | Hiện trạng | Ghi chú |
| --- | --- | --- |
| **Catalog** | Write event-sourced, read API Mongo/ES, relay trong API, SyncService worker | SyncService không được AppHost start; read models eventual; KL-11/13/14/18 |
| **Inventory** | JWT + tenant claim + operation permissions + PostgreSQL transaction/outbox | Production authorization bị chặn bởi AD-07/11/14/15; chưa auto-migrate |
| **Tenancy** | Inventory claim-based tenant; `Tenancy.Abstractions` có model/resolver nhưng hầu như chưa dùng | Chưa có tenant onboarding/custom domain/storefront routing |
| **Business SaaS** | Chưa có orders/customers/payments/templates/storefront | Chỉ là định hướng sản phẩm; không phải kiến trúc hiện tại |
| **Architecture** | Hai bounded context độc lập, shared libraries | Microservices đầy đủ là hướng tiến hóa có điều kiện; monolithic/modular là lựa chọn hợp lệ |

**Decision-recorded:** các trạng thái A4 (D-01 existing approved; phần lớn D-02–D-22 pending/proposed/deferred; AD-07/11/14/15 Production blockers) phải giữ nguyên; xem [A4 baseline](../../A4-3B-3.2-V1-Baseline-and-Authorization-Principle-Contract.md) và [decision register](../../A4-3B-3.3-Decision-Register.md).

## 6. Hai workflow xương sống cần nắm

1. **Catalog write → read model:** gRPC → MediatR command → aggregate → EventStoreDB append → relay → Kafka `catalog-projection` → SyncService → Mongo/ES/Redis → read API. Đây là flow **eventual consistency**.
2. **Inventory stock mutation:** gRPC + JWT → authorization behavior → MediatR handler → PostgreSQL transaction + advisory lock/row lock + outbox → commit → outbox publisher → Kafka `inventory.events`. Đây là flow **local atomicity + at-least-once publish**.

Chi tiết đầy đủ nằm trong [Architecture Learning Map](../architecture-learning-map.md) và các Module 02–06. Ở module này chỉ cần giải thích được sự khác nhau giữa **sync call**, **local transaction**, **async message** và **eventual read model**.

```mermaid
sequenceDiagram
  autonumber
  participant U as Người dùng / hệ thống gọi
  participant C as Catalog API
  participant I as Inventory API
  participant K as Kafka
  participant S as SyncService

  U->>C: gRPC CreateProduct
  C->>C: append EventStoreDB (local consistency)
  C-->>U: Success (chưa cần read model)
  C->>K: relay publish catalog-projection (async)
  K->>S: consume
  S->>S: update Mongo / ES / Redis
  U->>C: gRPC FindProductById
  C-->>U: NotFound nếu projection chưa xong, ProductDto nếu đã xong

  U->>I: gRPC ReserveStock + JWT
  I->>I: auth + transaction + lock + outbox
  I-->>U: Success(reservation)
  I->>K: outbox publisher gửi inventory.events (async)
```

## 7. Design decisions và trade-offs của kiến trúc hiện tại

| Quyết định | Lợi ích | Chi phí / rủi ro | Điều kiện thay đổi |
| --- | --- | --- | --- |
| Hai bounded context tách biệt thay vì một monolith chung schema | Học được hai style khác nhau; boundary rõ; không coupling write DB | Hiện chưa có workflow xuyên context; dữ liệu trùng lặp/khái niệm tenant khác nhau | Khi có Orders/Customers/Payments cần quyết định boundary và contract liên service |
| Catalog event sourcing + CQRS | Audit/replay, flexible read models, event-driven | Eventual read, projection defects, schema evolution khó, vận hành phức tạp | Nếu domain không cần event history/replay, state-based đơn giản hơn có thể phù hợp (xem Module 12) |
| Inventory relational + khóa bi quan | Invariant tồn kho rõ, transaction đơn giản trong một DB, dễ lý luận đồng thời | Lock contention, không scale write ngang dễ dàng, cần outbox để tích hợp | Khi throughput/contention tăng, cân nhắc partition/key thiết kế, optimistic hoặc event-driven; không mặc định bỏ transaction |
| Outbox thay vì ghi DB + Kafka trực tiếp | Tránh dual-write mất/không nhất quán | Outbox table tăng trưởng, publisher lease/retry/quarantine, at-least-once phức tạp | Khi không cần publish đáng tin cậy hoặc chấp nhận best-effort, có thể đơn giản hóa; production thường cần outbox/CDC |
| Relay event-store thay vì outbox cho Catalog | Event store đã là nguồn sự thật; không cần bảng outbox riêng | Phụ thuộc EventStoreDB persistent subscription, ordering/timeout, parked events | Khi dùng event store khác/broker native hoặc cần kiểm soát publish chặt hơn |

## 8. Failure scenarios ở mức hệ thống

- **SyncService không chạy:** Catalog write vẫn thành công nhưng read model không cập nhật; `FindById`/`FulltextSearch` trả `NotFound`/rỗng. Đây là expected eventual behavior + KL-18 local orchestration gap.
- **Kafka broker down:** Catalog relay retry/`Nack`, event có thể bị park sau timeout (KL-17/KL-39); Inventory outbox retry/backoff, sau budget có thể quarantine dù message hợp lệ (KL-38).
- **Handler/service restart giữa transaction/publish:** Inventory DB transaction rollback nếu chưa commit; nếu đã commit nhưng chưa publish, outbox row còn trong DB để publisher thử lại. Nếu publish xong nhưng chưa mark published, có thể duplicate (at-least-once).
- **Read model lệch do partial failure:** SyncService fan-out 3 store đồng thời; một store lỗi có thể tạo divergence/DLQ (KL-14/KL-32).
- **Catalog defect dữ liệu:** `ProductUpdatedEvent` bị route như create trong Mongo handler → `InvalidDataException` → DLQ; MongoDB không nhận update (KL-11). Đây là defect thực tế đã biết, không phải “eventual consistency bình thường”.

## 9. Bài tập và rubric

### Level 1 — Hiểu (không xem tài liệu)

1. Giải thích trong 2 phút: vì sao Catalog command không ghi trực tiếp Kafka? Điều gì xảy ra nếu handler ghi EventStoreDB thành công rồi process crash trước khi relay publish?
2. Kể tên 5 business capability người dùng muốn có nhưng **chưa triển khai** trong repo; nêu hệ quả nếu vẽ chúng vào current architecture.
3. Phân biệt deployable process và library bằng 3 ví dụ trong repo.

### Level 2 — Phân tích

1. Với `Catalog.Api` và `Catalog.SyncService`, lập bảng: tiến trình nào ghi/đọc store nào, qua giao thức nào, consistency ra sao. Chỉ ra hai chỗ có thể gây read model trống hoặc cũ.
2. Nếu Inventory commit transaction thành công nhưng outbox publisher chưa kịp publish, sau đó process bị kill và restart, event có mất không? Giải thích bằng cơ chế lưu trữ/publisher; nêu trường hợp nào event có thể bị gửi trùng.
3. Đọc `nShop.AppHost/AppHost.cs` và `Apis/Catalog/nShop.Catalog.SyncService/Program.cs`; giải thích vì sao chạy AppHost có thể không có read model Catalog.

### Level 3 — Thiết kế

1. Thiết kế thêm một workflow xuyên context: `CreateOrder` cần reserve stock Inventory. Chọn sync/async, vẽ sơ đồ, nêu contract, idempotency, tenant/authorization, failure/compensation và điều kiện production.
2. Đề xuất một cách vẽ lại architecture map cho nShop nếu chỉ được giữ 5 thành phần chính; giải thích điều gì bị lược và vì sao vẫn đủ để hiểu hệ thống.

### Level 4 — Chuyển giao

1. Một studio nhỏ chỉ có 20K người dùng, một team backend, cần bán hàng online trong 3 tháng. Hãy thiết kế kiến trúc đơn giản hơn nShop cho Catalog + Inventory + Orders; chỉ rõ phần nào nên dùng monolith/modular, khi nào mới tách event sourcing/outbox/microservices. Bảo vệ trade-off bằng chi phí, độ phức tạp vận hành và rủi ro.
2. Giả sử nShop muốn phục vụ 100K hoặc 1M tenant, hãy liệt kê những giả định cần đo (write QPS, item count, read/write ratio, tenant size, SLA) trước khi đề xuất tách service/shared DB/event streaming.

### Rubric tự đánh giá

Dùng rubric chung trong [Learning roadmap §5](../learning-roadmap.md). Tối thiểu đạt Level 1 khi trả lời đúng 3 câu không nhìn tài liệu; Level 2 khi trace đúng source và chỉ ra ít nhất 2 failure/limitation có bằng chứng; Level 3 khi thiết kế có trade-off, failure recovery, security/tenant và observability; Level 4 khi bảo vệ được phương án đơn giản hơn hoặc thích nghi được sang constraint khác mà không sao chép nShop.

## 10. Tự kiểm tra nhanh

- [ ] Tôi phân biệt được current, partial và proposed trong nShop.
- [ ] Tôi chỉ được dữ liệu nào thuộc Catalog, dữ liệu nào thuộc Inventory.
- [ ] Tôi giải thích được data flow của ít nhất một Catalog write và một Inventory mutation.
- [ ] Tôi biết các giới hạn vận hành chính: SyncService không auto-start, Catalog chưa auth/tenant, Inventory production auth bị block.
- [ ] Tôi đã ghi câu trả lời/bài tập vào [`progress-and-mastery.md`](../progress-and-mastery.md).
