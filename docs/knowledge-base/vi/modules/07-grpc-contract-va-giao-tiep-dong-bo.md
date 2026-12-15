# Module 07 — gRPC, contract và giao tiếp đồng bộ

> **Mức:** L1 — Core · **Trạng thái:** Source-verified · **Cập nhật:** 2026-12-15
>
> **Mandatory prerequisites:** [M01 — Hệ thống nShop](./01-he-thong-nshop-va-kien-truc.md)
>
> **Recommended background:** Protobuf/HTTP/2 cơ bản; [M02](./02-event-sourcing-cqrs-eventstoredb.md)/[M04](./04-projection-idempotency-va-nhat-quan-read-model.md) cho query path
>
> **Liên kết:** [Dossier tiếng Anh: Topic 04](../../learning/04-event-sourcing-and-cqrs.md) · [Topic 09](../../learning/09-multitenancy-and-security.md) · [AI catalog-write](../../ai/services/catalog-write.md) · [AI inventory](../../ai/services/inventory.md)

## 1. Mục tiêu học tập

1. Giải thích gRPC, Protocol Buffers, generated client/server và unary RPC trong nShop.
2. Trace request lifecycle từ client metadata/headers → API endpoint → handler → response/error.
3. Hiểu authentication propagation, tenant/actor context và error status mapping khác nhau giữa Catalog/Inventory.
4. Đánh giá contract evolution, deadlines/cancellation, retry và interoperability.
5. Nhận diện gap: RPC unimplemented, error mapping không nhất quán, thiếu deadline/retry policy, credential-neutral client.

## 2. Mental model: contract-first RPC

gRPC dùng **Protocol Buffers** làm IDL (interface definition language). File `.proto` định nghĩa service, RPC và message với field number. Build tool (`Grpc.Tools`) sinh ra base service phía server và client stub typed. Dữ liệu đi qua HTTP/2, mã hóa Protobuf nhị phân; mỗi call có metadata, deadline, cancellation token.

```mermaid
flowchart LR
  subgraph Contract[Contract]
    P[proto file<br/>service + messages + field numbers]
    GEN[Grpc.Tools generated code]
    P --> GEN
  end
  subgraph Server[Server]
    SVC[Generated ServiceBase] --> IMPL[CatalogApi / InventoryGrpcService]
    IMPL --> MED[MediatR handler]
  end
  subgraph ClientSide[Client]
    STUB[Generated ServiceClient] --> CH[Grpc.Net.Client / HTTP2 channel]
  end
  GEN --> STUB
  GEN --> SVC
  STUB -->|HTTP/2 + metadata| IMPL
```

**nShop hiện dùng:** toàn bộ RPC trong `catalog.proto` (18 RPC) và `inventory.proto` (9 RPC) đều là **unary RPC**. Server dùng `Grpc.AspNetCore`; client typed đăng ký qua `AddGrpcClient<T>` + service discovery. Không có custom gRPC interceptor trong repo; authentication/authorization chủ yếu qua ASP.NET middleware/JWT + MediatR behavior.

## 3. Contract của hai bounded context

### 3.1 Catalog (`Apis/Catalog/nShop.Catalog.Api/Protos/catalog.proto`)

- Service `catalog.CatalogService` gồm category/product/variant/variation/search RPC.
- 3 RPC chưa implement override: `FindCategories`, `FindProducts`, `UpdateProductGroups` → gRPC `Unimplemented` (KL-01).
- `GrpcCreateProductRequest`/`GrpcCreateCategoryRequest` chứa `tenant_id` trong request body; update/read không có tenant context đầy đủ (KL-03).
- Price trong proto là `double`; API không có auth/authorization; gRPC host map service không `RequireAuthorization`.
- Query path: `FindProductById`/`FindCategoryById` đọc MongoDB; `FulltextSearch` đọc Elasticsearch; create/update command ghi EventStoreDB.

### 3.2 Inventory (`Apis/Inventory/nShop.Inventory.Api/Protos/inventory.proto`)

- Service `inventory.InventoryService` gồm 9 unary RPC: balance read, reservation read/reserve/release/fulfill, stock receive/adjust/return/transfer.
- Quantity field dùng **decimal string** (`string`) thay vì float để giữ chính xác `numeric(18,3)` của PostgreSQL; UUID dùng string; timestamp dùng `google.protobuf.Timestamp`.
- Request không chứa `tenant_id`; tenant lấy duy nhất từ JWT claim `tenant_id`. Actor identity lấy từ `actor_kind` + mapped subject claim.
- Endpoint map `RequireAuthorization()` nên mọi RPC cần authenticated principal; sau đó outermost MediatR `AuthorizationBehavior` kiểm tra exact operation permission.

### 3.3 Client libraries

- `CatalogClientRegistrationExtensions.RegisterCatalogClient` đăng ký typed `CatalogServiceClient` với address + service discovery. Không cấu hình credential propagation/deadline mặc định trong repo.
- `InventoryClientRegistrationExtensions.RegisterInventoryClient` đăng ký typed `InventoryServiceClient` credential-neutral: **không** tự forward `Authorization` header ambient; caller phải truyền metadata auth rõ ràng. Background/system caller không được tự tạo/reuse token end-user.
- Cả hai client project tham chiếu web API project (layering coupling, KL-30) thay vì tách contract library độc lập.

## 4. Request lifecycle và error handling

```mermaid
sequenceDiagram
  autonumber
  participant C as gRPC client
  participant S as ASP.NET server (HTTP/2)
  participant A as Auth middleware/JWT
  participant GR as Generated service impl
  participant B as MediatR pipeline
  participant H as Handler

  C->>S: gRPC call (protobuf + metadata + deadline/cancellation)
  S->>A: nếu endpoint yêu cầu auth thì validate token/claims
  A-->>S: principal/claims hoặc Unauthenticated
  S->>GR: invoke override method
  GR->>GR: parse GUID/quantity, tạo command/query
  GR->>B: mediator.Send(...)
  B->>B: AuthorizationBehavior (Inventory) / validation/mapping (Catalog)
  B->>H: Handle
  H-->>B: Result / exception
  B-->>GR: result/exception
  GR-->>C: response hoặc RpcException(status, detail)
```

### 4.1 Error mapping hiện tại

- **Catalog:** handler trả `Result`/`Result<T>`; `CatalogApi.CreateRpcException` map `NotFound → NotFound`, `Invalid` hoặc lỗi `Validation → InvalidArgument`, còn lại `Internal`. Tuy nhiên nhiều handler không catch invariant exception (publish/unpublish/category), chỉ `UpdateProduct` catch concurrency error và map thành `ConcurrencyConflict` (hiện rơi vào `Internal`) → mapping không nhất quán (KL-02). Một số handler trả `ex.Message` ra client.
- **Inventory:** `InventoryGrpcService.MapError` map `InventoryError` enum: `InvalidExecutionContext → Unauthenticated`, `InvalidTenantContext`/`PermissionDenied → PermissionDenied`, `AuthorizationUnavailable → Unavailable`, invalid quantity/id/key/transfer → `InvalidArgument`, not found → `NotFound`, insufficient/state → `FailedPrecondition`, conflict → `AlreadyExists`; unknown exception → `Internal` với message chung (không lộ chi tiết).
- **Cancellation/deadline:** client generated call có `deadline`/`CancellationToken`; `ExecuteAsync` rethrow `RpcException`/`OperationCanceledException`; handler nhận cancellation token. Tuy nhiên server không đặt deadline/timeout mặc định cho DB/Redis/HTTP calls; cần client đặt deadline và server tôn trọng cancellation.

### 4.2 Contract evolution

- Protobuf field number là contract: không tái sử dụng/deleted field number; thêm field mới phải optional/backward-compatible; không đổi ý nghĩa field cũ.
- `optional` field trong proto cho phép phân biệt absent/default ở một số field; generated code dùng nullable.
- Nên giữ contract library độc lập với server implementation (nShop hiện chưa làm; client references API project).
- Không có versioning strategy cho gRPC/proto trong repo; cần quy ước khi mở rộng service.

## 5. Design decisions và trade-offs

| Quyết định | Lợi ích | Chi phí/rủi ro |
| --- | --- | --- |
| Dùng gRPC/Protobuf thay vì REST/JSON | Typed contract, hiệu năng HTTP/2, schema rõ, codegen | Khó debug bằng curl/browser; cần tooling; error mapping/status phải tự thiết kế; không có browser grpc-web |
| Unary RPC cho toàn bộ API | Đơn giản cho request/response CRUD | Chưa có streaming cho bulk/read model; client phải phân trang |
| Inventory quantity dùng decimal string | Giữ chính xác numeric(18,3), tránh lỗi double | Client phải parse/validate string; contract ít tiện dụng hơn |
| Catalog price dùng double | Đơn giản | Rủi ro rounding/precision nếu tích hợp thanh toán; cần quyết định decimal/money |
| Auth ở endpoint middleware + MediatR behavior | Tách authentication/authorization khỏi handler; fail closed | Catalog chưa có auth; authorization behavior chỉ bảo vệ request đã map; cần cẩn thận request mới/unmapped |
| Credential-neutral Inventory client | Tránh forward nhầm ambient token, phù hợp service/background | Caller phải tự truyền metadata; cần identity provider/credential management production |

## 6. Failure scenarios

| Kịch bản | Hành vi | Bài học |
| --- | --- | --- |
| Client gọi RPC chưa implement | Catalog trả `Unimplemented` | Contract expose nhiều RPC hơn implementation; cần giới hạn public contract hoặc implement |
| Client mất kết nối sau khi server commit | Client không biết thành công; retry có thể duplicate (Catalog write) hoặc idempotent (InventoryReceive) | Phân biệt operation idempotent vs non-idempotent; deadline/retry policy |
| Token thiếu/sai/tenant claim lỗi | Inventory middleware/behavior fail closed → Unauthenticated/PermissionDenied | Test negative claims; không fallback sang tenant request body |
| Handler throw exception ngoài dự kiến | Catalog có thể lộ `ex.Message`/Unknown; Inventory trả Internal generic | Error mapping tập trung; không lộ internals |
| Server chậm/không phản hồi | Không có deadline mặc định; client có thể chờ; DB lock chờ lâu | Đặt deadline/cancellation, timeout DB/lock, observability |
| Client dùng lại Inventory client để gọi thay mặt user khác | Client không forward ambient token; phải truyền metadata đúng | Tránh token confusion/delegation không kiểm soát; cần service identity production |

## 7. Bài tập và rubric

### Level 1 — Hiểu

1. Protobuf giải quyết vấn đề gì so với JSON/REST? Field number có ý nghĩa gì khi evolve contract?
2. Vì sao Inventory quantity dùng string thay vì double? Nêu một lỗi có thể xảy ra nếu dùng double cho tiền/tồn kho.
3. Phân biệt authentication, authorization và tenant resolution trong một request Inventory.

### Level 2 — Phân tích

1. Trace `ReserveStock` từ client metadata đến handler; chỉ ra nơi token được validate, nơi operation permission được kiểm tra, nơi `tenant_id` được lấy.
2. So sánh error mapping của Catalog và Inventory. Chỉ ra 3 trường hợp cùng loại lỗi nhưng status/detail khác nhau và hậu quả cho client.
3. Giải thích vì sao Inventory client không tự forward `Authorization`; nếu một service gọi Inventory thay mặt user, cần thiết kế gì?

### Level 3 — Thiết kế

1. Thiết kế contract gRPC mới cho `Orders` gọi Inventory reserve, gồm request/response, error codes, idempotency key, tenant/actor context, deadline/retry, versioning. So sánh sync gRPC với async event.
2. Thiết kế error mapping chuẩn cho Catalog (không phá client hiện tại) và interceptor/behavior xử lý correlation ID, authorization, exception logging mà không lộ internal detail. Nêu test matrix.

### Level 4 — Chuyển giao

1. Một hệ thống có cả web client và service-to-service gọi API nội bộ. Hãy chọn gRPC/REST/GraphQL cho từng loại caller, thiết kế contract/versioning/auth/deadline và giải thích khi nào nên dùng gateway/BFF.
2. Thiết kế cơ chế service-to-service authentication/delegation cho Inventory khi caller là background system, đảm bảo không giả mạo user, có audit/revocation (liên kết A4 AD-07/11/14/15). Nêu rõ đâu là Proposed/Unknown.

### Rubric

Dùng rubric chung [Learning roadmap §5](../learning-roadmap.md). Điểm tối thiểu: Level 1 đúng Protobuf/decimal/auth terms; Level 2 trace đúng source/error mapping; Level 3 contract đầy đủ failure/versioning/security; Level 4 so sánh caller types và thiết kế delegation có kiểm soát.

## 8. Tự kiểm tra nhanh

- [ ] Tôi trace được một gRPC call qua HTTP/2, generated stub, middleware, MediatR, handler.
- [ ] Tôi phân biệt auth/authorization/tenant và biết Catalog đang thiếu gì.
- [ ] Tôi biết vì sao Inventory dùng decimal string và Catalog dùng double.
- [ ] Tôi nêu được 3 rủi ro contract/error/deadline và cách giảm thiểu.
- [ ] Tôi đã ghi kết quả bài tập vào [`progress-and-mastery.md`](../progress-and-mastery.md).
