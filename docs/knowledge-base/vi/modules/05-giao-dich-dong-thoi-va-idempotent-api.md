# Module 05 — Giao dịch, đồng thời và Idempotent API

> **Mức:** L1 — Core · **Trạng thái:** Source-verified; database locks được Test-asserted bởi integration tests (chưa chạy lại trong mission này) · **Cập nhật:** 2026-12-15
>
> **Mandatory prerequisites:** [M01 — Hệ thống nShop](./01-he-thong-nshop-va-kien-truc.md), [M02 — Event Sourcing](./02-event-sourcing-cqrs-eventstoredb.md)
>
> **Recommended background:** SQL transaction/locking cơ bản; [M03 — Kafka](./03-kafka-va-giao-tiep-bat-dong-bo.md) cho delivery semantics
>
> **Liên kết:** [Dossier tiếng Anh: Topic 05](../../learning/05-transactional-outbox.md) · [Topic 06](../../learning/06-concurrency-control.md) · [Topic 07](../../learning/07-idempotent-apis.md) · [AI inventory](../../ai/services/inventory.md) · [ConcurrencyStrategy.md](../../../../Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/ConcurrencyStrategy.md)

## 1. Mục tiêu học tập

1. Phân biệt optimistic vs pessimistic concurrency và chọn đúng ngữ cảnh.
2. Giải thích transaction boundary, isolation, advisory lock, row lock, lock ordering và deadlock.
3. Trace các thao tác Inventory: Reserve, Release, Fulfill, Receive, Adjust, Return, Transfer.
4. Giải thích idempotency key, request ID, fingerprint, stored result, conflict semantics.
5. Phân tích lỗi retry-safe của Inventory và Catalog; nhận diện giới hạn KL-22, KL-23, KL-31, KL-43.

## 2. Vấn đề: tại sao cần concurrency + idempotency?

Với HTTP/gRPC và mạng, client không biết một request timeout là **chưa đến server**, **đang xử lý**, hay **đã commit nhưng mất response**. Đồng thời nhiều request có thể cùng đọc/ghi một balance. Nếu không kiểm soát:

- Hai request cùng reserve có thể oversell.
- Hai transfer ngược chiều có thể deadlock.
- Retry sau timeout có thể tạo duplicate reservation/movement hoặc trả conflict khó hiểu.
- Concurrent update Catalog có thể ghi đè lịch sử event.

nShop dùng hai triết lý cho hai bounded context:

- **Catalog:** optimistic concurrency bằng expected stream revision.
- **Inventory:** pessimistic concurrency trong PostgreSQL transaction bằng advisory lock + `SELECT ... FOR UPDATE`, kết hợp idempotency record/fingerprint.

```mermaid
flowchart LR
  subgraph Opt[Optimistic — Catalog]
    O1[Load stream rev=N] --> O2[Decide + append expected N]
    O2 -->|N còn đúng| O3[Append thành công rev=N+1]
    O2 -->|đã có người append| O4[WrongExpectedVersionException → reload/retry/conflict]
  end
  subgraph Pess[Pessimistic — Inventory]
    P1[BEGIN transaction] --> P2[Acquire advisory lock theo thứ tự]
    P2 --> P3[SELECT ... FOR UPDATE]
    P3 --> P4[Check invariant + mutate]
    P4 --> P5[Save outbox/idempotency + COMMIT]
  end
```

## 3. Inventory transaction và lock hierarchy

### 3.1 Các bảng và transaction boundary

Inventory dùng một `InventoryDbContext`/PostgreSQL transaction cho business change + idempotency record + outbox row. `IInventoryUnitOfWork` bọc `BeginTransactionAsync`/`SaveChangesAsync`; handlers gọi transaction và commit tường minh. Nếu handler return sớm (duplicate/invalid) trước commit, transaction dispose rollback — không tạo side effect ngoài ý muốn.

Các bảng chính:

- `stock_balances` khóa `(tenant_id, warehouse_id, variant_id)`, check on-hand/reserved.
- `stock_reservations` khóa `(tenant_id, id)` + unique `(tenant_id, reservation_request_id)`.
- `stock_movements` append-only/immutable trong DbContext; index theo tenant/warehouse/variant/time và tenant/reference.
- `inventory_operation_requests` composite key `(tenant_id, operation_type, idempotency_key)` lưu fingerprint + result snapshot.
- `outbox_messages` trong cùng transaction, **không** có tenant filter; publisher chạy tenant `Guid.Empty`.

### 3.2 Lock ordering — tránh deadlock

Thứ tự khóa được thiết kế có chủ đích:

1. **Operation/request lock** cho idempotency (ví dụ `Reserve` khóa request ID; `Receive/Adjust/Return` khóa `"<Op>:<key:N>"`).
2. **Reservation lock** (nếu có) bằng `FOR UPDATE` trên reservation.
3. **Balance advisory lock** cho từng balance, bằng `pg_advisory_xact_lock(hashtext(tenantId), hashtext(warehouseId + ":" + variantId))`.
4. **Balance row lock** `SELECT ... FOR UPDATE`.
5. Với **Transfer**, khóa hai balance theo **GUID order** của `(warehouse, variant)` để mọi transaction khóa cùng thứ tự, tránh deadlock chéo.

```mermaid
sequenceDiagram
  autonumber
  participant H1 as Transfer A→B
  participant H2 as Transfer B→A
  participant DB as PostgreSQL

  H1->>DB: BEGIN + advisory lock operation key
  H2->>DB: BEGIN + advisory lock operation key khác
  H1->>DB: lock balance có GUID nhỏ hơn
  H2->>DB: chờ balance GUID nhỏ hơn? (cùng thứ tự)
  H1->>DB: lock balance còn lại
  H1->>DB: update source/destination, movements, outbox? (transfer không outbox)
  H1->>DB: COMMIT
  H2->>DB: tiếp tục lock theo cùng thứ tự
  H2->>DB: COMMIT
  Note over H1,H2: Lock ordering đúng là điều kiện để tránh deadlock, đây là lý do phải giữ thứ tự khi thêm operation mới.
```

**Caveat:** Deadlock-freedom là **Inference** từ phân tích lock-order; test opposing-transfer là Test-asserted (integration test), chưa có bằng chứng runtime trong mission này. Hiện không có lock/statement timeout, concurrency token, deadline DB (Source-verified; đây là operational gap được phân tích trong dossier Topic 06, không nhầm với KL-06 là lỗi kế thừa event; chưa có KL entry riêng) → contention có thể chờ theo timeout mặc định.

### 3.3 Idempotency trong Inventory

Ba cơ chế khác nhau:

| Cơ chế | Dùng cho | Hành vi |
| --- | --- | --- |
| **Reservation request ID** | `ReserveStock` | Cùng `reservation_request_id` + cùng payload → trả existing reservation; khác payload → `IdempotencyConflict` (`AlreadyExists`). |
| **Idempotency key + fingerprint** | Receive/Adjust/Return/Transfer | Lưu operation request record trong transaction; key trùng + fingerprint khớp → replay stored result; key trùng + payload khác → conflict. Fingerprint canonical hóa field semantically, dùng SHA-256. |
| **Effect idempotent theo state machine** | Release/Fulfill | Không có idempotency key; gọi lần hai không đổi state/không tạo event, nhưng response có thể `InvalidReservationState` (`FailedPrecondition`) sau khi response đầu bị mất (KL-22). |

```mermaid
flowchart TD
  A[Receive/Adjust/Return/Transfer request] --> B[Acquire operation advisory lock]
  B --> C{Tìm operation record theo tenant + op + key?}
  C -->|không có| D[Lock balance + FOR UPDATE]
  D --> E[Validate + mutate + create movement + outbox nếu có]
  E --> F[Insert operation record fingerprint + result snapshot]
  F --> G[SaveChanges + COMMIT]
  C -->|có, fingerprint khớp| H[Replay stored result]
  C -->|có, fingerprint khác| I[IdempotencyConflict → gRPC AlreadyExists]
```

**Chi tiết fingerprint:** `OperationRequestFingerprint.Create` ghép length-prefix + field theo thứ tự cố định; GUID dùng format `N`; decimal dùng invariant `G29`; optional GUID dùng `-`; snapshot balance lưu JSON. Điều này tránh va chạm do nối chuỗi và đảm bảo cùng semantic payload cho cùng hash.

### 3.4 State machine của reservation

```mermaid
stateDiagram-v2
  [*] --> Reserved: ReserveStock tạo reservation
  Reserved --> Released: ReleaseStockReservation
  Reserved --> Fulfilled: FulfillStockReservation
  Released --> [*]
  Fulfilled --> [*]
  note right of Released: gọi lại Release/Fulfill trả FailedPrecondition (effect không đổi, KL-22)
```

State transition được bảo vệ trong `StockReservation.EnsureReserved`; release/fulfill không có idempotency key nên client cần query reservation khi response bị mất.

**Giới hạn/idempotency gap:**

- Release/Fulfill không có idempotency key; client cần `GetStockReservation` để phân biệt thành công vs thua race (KL-22).
- Adjust/Return/Transfer không ghi integration event vào outbox dù có movement (KL-23 documented scope); event stream không phải ledger đầy đủ cho on-hand.
- Catalog writes không retry-safe như Inventory: create/add variant sinh ID mới mỗi retry; `Update*` có thể append redundant event (KL-43).
- `Reserve` trả existing reservation khi cùng request ID nhưng không replay response snapshot; xem hành vi hợp đồng hiện tại trong handler/test.

## 4. Transaction, isolation và database migration

- EF Core dùng Npgsql; transaction isolation hiện để mặc định PostgreSQL (`READ COMMITTED`) vì không cấu hình riêng. Ở mức này, `FOR UPDATE` + advisory lock bảo vệ invariant; nhưng cần hiểu read committed không ngăn phantom/lost update nếu thiếu lock.
- Constraint/CHECK/index là lớp bảo vệ cuối (unique reservation request, numeric precision, reserved ≤ on-hand).
- **Không auto-migrate:** production code không gọi `Migrate()`; integration tests mới migrate. Fresh DB theo AppHost không có schema cho tới khi operator chạy EF migration (KL-31). Migration là bước deployment có kiểm soát, không chạy đồng thời từ mọi instance.
- `ValidateTrackedChanges` kiểm tra tenant của entity tracked + cấm sửa/xóa `StockMovement`; set-based `ExecuteUpdate`/`ExecuteDelete`/`ExecuteSql` bypass change tracker (xem Module 08/09).

## 5. So sánh optimistic vs pessimistic

| Tiêu chí | Optimistic (Catalog ES revision) | Pessimistic (Inventory locks) |
| --- | --- | --- |
| Khi nào conflict phát hiện | Lúc append | Bị block/chờ lock hoặc check sau khi acquire |
| Chi phí khi contention thấp | Thấp; không giữ lock | Có overhead lock/transaction |
| Khi contention cao | Nhiều retry/conflict; cần client/handler backoff | Serialize tại lock; nguy cơ chờ lâu/deadlock nếu thứ tự sai |
| Phù hợp | Aggregate event stream, ít conflict, cần audit | Invariant tài nguyên dùng chung (tồn kho), cần transaction nhiều bảng |
| Điểm yếu trong nShop | Conflict error mapping chưa nhất quán; retry tạo duplicate nếu không idempotent | Không có timeout; lock ordering phải kỷ luật; khó scale write ngang |

**Không có lựa chọn nào “luôn đúng”.** Nếu tranh chấp thấp và cần lịch sử → optimistic/event sourcing hợp lý. Nếu cần invariant chặt giữa nhiều dòng/bảng và tải ghi vừa phải → pessimistic transaction dễ lý luận. Khi tải tăng có thể kết hợp partition key, queue hóa theo key, hoặc thiết kế lại boundary.

## 6. Failure scenarios

| Kịch bản | Hành vi hiện tại | Recovery / bài học |
| --- | --- | --- |
| Hai Reserve cùng request ID cùng payload | Serialize bằng request lock; một transaction tạo, transaction sau thấy duplicate và trả success existing | Idempotent theo request ID; không tạo movement trùng |
| Hai Reserve cùng key khác payload | Transaction sau thấy record/fingerprint khác → `IdempotencyConflict` | Client không reuse key với payload khác |
| Hai Transfer ngược chiều | Khóa balance theo GUID order; không deadlock nếu giữ đúng thứ tự | Test opposing-transfer khẳng định; vẫn cần timeout/monitoring production |
| Handler throw sau khi update balance trước commit | Transaction rollback toàn bộ balance/movement/outbox/idempotency | Atomicity là lý do đặt mọi write trong cùng transaction |
| Retry Receive sau timeout mất response | Fingerprint replay stored result | Response replay ổn định cho Receive/Adjust/Return/Transfer |
| Retry Release/Fulfill sau mất response | Effect không đổi nhưng response có thể `FailedPrecondition` | Client query reservation; cải thiện contract nếu cần replay |
| DB down/lock chờ lâu | Request fail/timeout ở client/connection; không có timeout lock nội bộ | Cần statement/lock timeout, health, retry policy phù hợp |

## 7. Bài tập và rubric

### Level 1 — Hiểu

1. Giải thích khác nhau giữa optimistic và pessimistic concurrency; nêu một ví dụ nShop cho mỗi loại.
2. Idempotency key khác request ID/operation key ở điểm nào? Fingerprint dùng để làm gì?
3. Vì sao phải khóa operation trước rồi mới khóa balance? Nếu đảo thứ tự có thể xảy ra gì?

### Level 2 — Phân tích

1. Trace `ReceiveStock` với một idempotency key mới, rồi retry cùng key cùng payload, rồi retry cùng key khác payload. Nêu bảng/khóa/transaction và response từng bước.
2. Phân tích kịch bản hai transfer A→B và B→A. Nêu thứ tự lock và nơi deadlock có thể xảy ra nếu code khóa theo thứ tự request; đề xuất cách sửa.
3. So sánh retry-safety của `CreateProduct`, `UpdateProduct`, `ReceiveStock`, `ReleaseStockReservation` dựa trên source/tests.

### Level 3 — Thiết kế

1. Thiết kế `TransferStock` mới có thêm kiểm tra warehouse tồn tại/tenant hợp lệ (giả định đã có Warehouse service). Nêu transaction/lock order, call ngoài transaction hay không, idempotency, outbox, failure/compensation và authorization.
2. Thiết kế cơ chế idempotency cho `ReleaseStockReservation`/`FulfillStockReservation` để retry trả cùng response. So sánh lưu operation result snapshot vs replay theo state machine; nêu schema, migration, conflict semantics.

### Level 4 — Chuyển giao

1. Một hệ thống đặt vé có 2 loại ghế dùng chung một DB, cần chống oversell và hỗ trợ retry. Thiết kế lock/key/isolation/fingerprint cho hệ thống đó, sau đó chỉ ra khi nào nên chuyển sang event sourcing hoặc distributed reservation service.
2. Thiết kế kiểm chứng deadlock/contention cho một flow mới mà không chỉ dựa vào test “hai request ngược chiều”. Nêu chiến lược test, property, staging load test và observability.

### Rubric

Dùng rubric chung [Learning roadmap §5](../learning-roadmap.md). Điểm tối thiểu: Level 1 giải thích đúng concurrency/idempotency; Level 2 trace đúng table/lock/response; Level 3 có 2 phương án + failure/security; Level 4 thiết kế được cơ chế tương đương trong domain khác.

## 8. Tự kiểm tra nhanh

- [ ] Tôi vẽ được lock hierarchy và giải thích lý do GUID ordering cho transfer.
- [ ] Tôi phân biệt 3 cơ chế idempotency trong Inventory.
- [ ] Tôi biết transaction boundary và nơi gọi commit/rollback.
- [ ] Tôi biết vì sao migration không autostart và rủi ro vận hành.
- [ ] Tôi đã ghi kết quả bài tập vào [`progress-and-mastery.md`](../progress-and-mastery.md).
