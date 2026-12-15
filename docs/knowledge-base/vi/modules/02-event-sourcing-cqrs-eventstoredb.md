# Module 02 — Event Sourcing, CQRS và EventStoreDB

> **Mức:** L1 — Core · **Trạng thái:** Source-verified; các hành vi runtime ghi rõ phạm vi · **Cập nhật:** 2026-12-15
>
> **Mandatory prerequisites:** [M01 — Hệ thống nShop và kiến trúc](./01-he-thong-nshop-va-kien-truc.md)
>
> **Recommended background:** DDD/aggregate cơ bản (được giới thiệu trong module); event/stream/revision; replay và eventual consistency
>
> **Liên kết:** [Architecture map](../architecture-learning-map.md) · [Dossier tiếng Anh: Topic 04](../../learning/04-event-sourcing-and-cqrs.md) · [AI catalog-write](../../ai/services/catalog-write.md) · [AI repository map](../../ai/repository-map.md)

## 1. Mục tiêu học tập

1. Phân biệt **event** và **state**, **event sourcing** và **state-based persistence**.
2. Giải thích stream, event revision/version, aggregate fold và optimistic concurrency.
3. Trace vòng đời một command Catalog từ aggregate đến append stream và load lại/replay.
4. Giải thích CQRS trong nShop: write model ở EventStoreDB, read model ở Mongo/ES/Redis.
5. Nhận diện các giới hạn thực tế: event type naming, namespace move, unknown event skip, event evolution, `FindAsync` version semantics, retry safety.

## 2. Mental model: event là sự thật đã xảy ra

Trong state-based persistence, ta lưu trạng thái hiện tại và ghi đè khi thay đổi. Trong event sourcing, ta lưu **chuỗi sự kiện bất biến** theo thứ tự; state hiện tại là kết quả của việc “fold” (áp dụng tuần tự) các event đó.

```mermaid
flowchart LR
  subgraph StateBased[State-based]
    S1[(Current row: qty=10)] -->|UPDATE qty=7| S2[(Current row: qty=7)]
  end
  subgraph EventSourced[Event-sourced]
    E1[Event 0: ProductCreated<br/>name=A, state=Draft] --> E2[Event 1: ProductPublished]
    E2 --> E3[Event 2: ProductUpdated<br/>name=B]
    E3 --> FOLD[Aggregate fold theo Project/Apply]
    FOLD --> STATE[Current state: name=B, Published]
  end
```

**nShop áp dụng cho:** Catalog aggregates `Product` và `Category`. Event được append vào stream có tên là GUID của aggregate; khi load, repository đọc stream forward, resolve CLR type từ event type name và gọi `Project`/`Apply` để dựng lại state.

**Không áp dụng cho:** Inventory đang dùng relational state trong PostgreSQL (balance/reservation/movement). Inventory có `StockMovement` như ledger movement nhưng **không** event-sourced: state hiện tại nằm trong các bảng và được cập nhật trong transaction.

## 3. Cơ chế hoạt động

### 3.1 Aggregate, command, event, apply

- **Aggregate** là consistency boundary: `Product`, `Category`. Nó giữ invariant trong lúc xử lý command và tạo domain event.
- **Command handler** load aggregate → gọi method nghiệp vụ → lưu aggregate bằng `IEventRepository.AddAsync`/`UpdateAsync`.
- **Domain event** là fact đã xảy ra, được serialize JSON với tên type CLR `FullName` (namespace `nShop.Catalog.DomainEvents`).
- **`Project(object)`/`Apply`** vừa xử lý event mới vừa dùng khi replay; invariant cũng chạy khi replay (nếu luật bị siết chặt, stream cũ có thể không load được).

### 3.2 Stream và revision: optimistic concurrency

Mỗi aggregate = một stream. Command tạo mới append với `StreamState.NoStream`. Command update append với `expectedRevision = aggregate.Version` (thực tế `UpdateAsync` dùng `version ?? aggregate.Version`). Nếu một request khác đã append trước, EventStoreDB trả `WrongExpectedVersionException`; command thua phải reload và xử lý lại hoặc trả conflict.

```mermaid
sequenceDiagram
  autonumber
  participant H as Handler
  participant P as Product aggregate
  participant R as EventStoreDBRepository
  participant ES as EventStoreDB

  H->>R: FindAsync(id)
  R->>ES: ReadStreamAsync forward from start
  ES-->>R: Events 0..N
  R->>P: Project từng event, Version = EventNumber
  R-->>H: Product(version=N)
  H->>P: gọi method command (Check invariant + tạo event)
  P-->>H: PendingEvents
  H->>R: UpdateAsync(id, product)
  R->>ES: AppendToStream(expectedRevision = N)
  alt chưa ai append sau revision N
    ES-->>R: next revision N+1
    R-->>H: Success
  else có request khác append trước
    ES-->>R: WrongExpectedVersionException
    R-->>H: exception (hiện chỉ UpdateProduct map thành conflict, KL-02)
  end
```

**Giới hạn hiện tại của Catalog:** chỉ `UpdateProduct` bắt `WrongExpectedVersionException` và map thành `ResultError("ConcurrencyConflict")` (nhưng gRPC status hiện map tổng quát thành `Internal`); nhiều handler khác để exception thoát hoặc map không nhất quán (KL-02). Catalog writes không retry-safe theo nghĩa idempotent tạo mới: `CreateProduct`/`CreateCategory`/`AddVariant` sinh ID mới mỗi lần (KL-43).

### 3.3 CQRS: tách write model và read model

CQRS không bắt buộc event sourcing, nhưng nShop kết hợp cả hai ở Catalog:

- **Write model:** gRPC command → MediatR → aggregate → EventStoreDB append.
- **Read model:** `ProductDto`/`CategoryDto` ở MongoDB; `ProductIndexDocument` ở Elasticsearch; cache Redis. SyncService tiêu thụ Kafka và cập nhật các store bất đồng bộ.
- **Read API:** `FindProductById`/`FindCategoryById` đọc MongoDB; `FulltextSearch` đọc Elasticsearch. API **không** đọc trực tiếp EventStoreDB để trả query (một số query handler EventStoreDB không được gRPC dùng).

```mermaid
flowchart LR
  subgraph Write[Write side — consistency tức thời theo stream]
    G[gRPC command] --> M[MediatR handler] --> A[Aggregate Product/Category]
    A --> R[EventStoreDBRepository]
    R --> ES[(EventStoreDB stream)]
  end
  subgraph Publish[Publishing]
    ES --> RELAY[Catalog relays]
    RELAY --> K{{Kafka}}
  end
  subgraph ReadSide[Read side — eventual consistency]
    K --> SYNC[SyncService]
    SYNC --> MONGO[(MongoDB ProductDto/CategoryDto)]
    SYNC --> ELS[(Elasticsearch productindexdocument)]
    SYNC --> REDIS[(Redis)]
    Q[gRPC query] --> MONGO
    Q --> ELS
  end
```

**Hệ quả thiết kế:** write thành công không đảm bảo query đọc được ngay. Client có thể nhận `NotFound` cho tới khi projection xử lý xong; `Put`/index/cache có thể lệch nhau nếu partial failure (xem Module 04).

### 3.4 Persistent subscription và relay

Catalog API host hai relay worker độc lập đọc `$all` bằng EventStoreDB persistent subscription: group `catalog-integration` phát integration event đã map sang topic `catalog`; group `catalog-projection` phát raw domain event sang `catalog-projection`. Cả hai worker tạo group nếu chưa có (start position cấu hình bắt buộc), ack sau khi Kafka xác nhận, `Nack(Retry)` khi lỗi produce, park khi poison/không resolve được type. Chi tiết ở Module 03 và Topic 02 dossier.

## 4. Event evolution, naming và các lỗi cần biết

### 4.1 Event type là persisted contract

EventStoreDB lưu event type là **CLR `FullName`** (`nShop.Catalog.DomainEvents.<TypeName>`), payload JSON serialize theo runtime type. Vì vậy:

- Đổi tên class hoặc move namespace có thể làm event cũ không resolve được.
- Property rename làm event cũ deserialize với giá trị mặc định, không báo lỗi.
- Không có schema registry/version field cho Catalog domain events.
- Cách duy nhất hiện có để tương thích dữ liệu cũ là chuẩn hóa khi đọc (ví dụ `NormalizeLegacyParentId` cho Category).

### 4.2 Hai trường hợp move namespace — wording đã được sửa trong Batch 1

- Event cũ vẫn mang namespace cũ `nShop.Catalog.DomainEvents.*` (vì đã append như vậy): classifier Catalog vẫn coi là Catalog-owned; `ToType` không resolve được → repo load bỏ qua event nhưng vẫn tăng `Version` (KL-41), còn relay **park** event.
- Event mới ghi dưới namespace đã move (ví dụ namespace khác): classifier thấy prefix không còn khớp Catalog namespace → acknowledge như event “không thuộc Catalog” (không publish). Trong flow integration/projection, đây là hành vi “foreign event”, không phải park.

### 4.3 Unknown event khi load và `FindAsync` version

- `EventStoreDBRepository.CreateEvent` trả `null` nếu không resolve type; vòng fold bỏ qua `Project` nhưng vẫn gán `Version = EventNumber`. Aggregate có thể load với version mới nhất nhưng thiếu tác động của event → command tiếp theo có thể ghi đè/append dựa trên state sai (KL-41).
- `FindAsync(id, version)` truyền `version` làm **start position** đọc forward, không phải “load tại version”; caller hiện tại chỉ truyền `null`/bỏ qua nên là latent trap (KL-42).

## 5. Design decisions và trade-offs

| Quyết định | Lợi ích | Chi phí/rủi ro | Khi nào xem lại |
| --- | --- | --- | --- |
| Event sourcing cho Catalog | Audit đầy đủ, replay/rebuild read model, mô hình hóa thay đổi domain rõ | Event evolution khó; projection defects ảnh hưởng read; cần vận hành event store | Khi domain không cần lịch sử/replay hoặc team chưa vận hành được eventual projection |
| Optimistic concurrency theo stream revision | Không giữ lock lâu; conflict chỉ ở stream bị append đồng thời | Client/handler phải xử lý conflict; hiện error mapping chưa nhất quán | Khi contention cao trên cùng aggregate → retry/backoff hoặc thiết kế lại boundary |
| CQRS read model riêng | Query tối ưu, tách tải đọc/ghi | Eventual consistency, idempotency, ordering, partial failure, schema sync | Khi read đơn giản có thể đọc trực tiếp state; khi cần strict read sau write |
| `FullName` làm event type | Đơn giản, không cần registry | Rename/move phá persisted history (KL-05/41) | Khi cần contract ổn định lâu dài → event type registry/versioning + migration plan |
| Aggregate event store đồng thời là outbox | Không cần bảng outbox riêng cho Catalog | Phụ thuộc subscription/relay, timeout/park/ordering issues (KL-17/39) | Khi broker không ổn định hoặc cần publish semantics kiểm soát hơn → outbox/connector/transactional log |

## 6. Failure scenarios và recovery

| Tình huống | Hành vi hiện tại | Điều cần làm / học |
| --- | --- | --- |
| Hai command update cùng stream | Một append thắng, một append nhận `WrongExpectedVersionException` | Reload aggregate, retry hoặc trả conflict đúng status; sửa KL-02 mapping |
| Event bị rename/move | Aggregate load bỏ qua event (KL-41) và relay park; event mới namespace khác bị ack foreign | Không rename/move tùy tiện; cần migration/versioning + kiểm tra replay |
| Event property đổi type/name | JSON cũ load với default hoặc lỗi deserialize | Schema/versioning, contract test, replay test trên stream mẫu |
| EventStoreDB unavailable | Command fail; relay không publish/retry | Read model có thể stale; cần health/alert/retry; hiện catalog API không có auth/ops hardening |
| Replay làm hỏng read model | Không có snapshot/rebuild tooling hoàn chỉnh | Cần chiến lược reset offset/rebuild an toàn; lưu ý KL-11/KL-13/KL-15 |
| Retry tạo command | Catalog create/add variant sinh ID mới → duplicate (KL-43) | Thêm idempotency key/client request ID hoặc chấp nhận duplicate có kiểm soát |

## 7. Bài tập và rubric

### Level 1 — Hiểu

1. Giải thích bằng lời của bạn: vì sao `Product` state có thể dựng lại từ event stream? Nếu xóa toàn bộ read model, có thể dựng lại không, dựa vào đâu?
2. Event type trong nShop được lưu như thế nào? Vì sao đổi tên class có thể làm hỏng dữ liệu cũ?

### Level 2 — Phân tích

1. Trace `CreateProduct` và `UpdateProduct` qua `CatalogApi` → handler → aggregate → `EventStoreDBRepository`. Chỉ ra nơi revision được kiểm tra và nơi conflict hiện chưa được map đúng.
2. Với kịch bản hai client cùng update một Product ở revision 3, mô tả bước nào thành công/thất bại và dữ liệu read model có thể bị ảnh hưởng thế nào nếu retry không đúng.
3. Giải thích vì sao `FindAsync(id, version)` hiện là latent bug (KL-42); nêu cách sửa API/behavior.

### Level 3 — Thiết kế

1. Thiết kế chiến lược event evolution cho Catalog khi cần đổi tên `ProductUpdatedEvent` và thêm field `UpdatedBy`. So sánh 2 phương án (giữ tên + thêm field mặc định; event type versioning/upcaster). Nêu ảnh hưởng tới aggregate replay, relay, projection, test.
2. Đề xuất một read model mới “Product list theo category, chỉ published”, thiết kế event cần thiết, projection handler idempotent, revision guard và cách rebuild.

### Level 4 — Chuyển giao

1. Một hệ thống quản lý đơn hàng có yêu cầu audit đầy đủ nhưng không cần replay read model thường xuyên. Có nên dùng event sourcing không? Hãy so sánh với “audit log/append-only table + state table” và đưa ra quyết định dựa trên chi phí, team, yêu cầu nhất quán.
2. Thiết kế event contract cho một domain mới (ví dụ `Payment`) có versioning, idempotency, tenant isolation và khả năng replay mà không phụ thuộc CLR `FullName`; giải thích cách bạn migrate từ cách làm của Catalog.

### Rubric

Dùng rubric chung trong [Learning roadmap §5](../learning-roadmap.md). Điểm tối thiểu: Level 1 giải thích đúng event/state/revision; Level 2 trace đúng và chỉ ra ít nhất 3 limitation (KL-05/41/42/02/43); Level 3 có ít nhất 2 phương án và failure/recovery; Level 4 bảo vệ được quyết định không dùng event sourcing khi không cần.

## 8. Tự kiểm tra nhanh

- [ ] Tôi vẽ được vòng load → decide → append → replay.
- [ ] Tôi giải thích được optimistic concurrency bằng expected revision.
- [ ] Tôi phân biệt event cũ/namespace cũ với event mới/namespace mới khi move class.
- [ ] Tôi biết read model là eventual và nêu được 2 defect thực tế ảnh hưởng read model.
- [ ] Tôi đã làm ít nhất 1 bài Level 3 và ghi vào [`progress-and-mastery.md`](../progress-and-mastery.md).
