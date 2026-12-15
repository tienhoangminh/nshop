# Module 08 — Multi-tenancy, bảo mật và ủy quyền

> **Mức:** L1 — Core · **Trạng thái:** Source-verified + Decision-recorded (A4); test evidence ghi nhận lịch sử/A4, không chạy lại trong mission này · **Cập nhật:** 2026-12-15
>
> **Mandatory prerequisites:** [M01 — Hệ thống nShop](./01-he-thong-nshop-va-kien-truc.md)
>
> **Recommended background:** OAuth2/JWT, EF Core query filters; [M05](./05-giao-dich-dong-thoi-va-idempotent-api.md), [M06](./06-transactional-outbox-va-phat-hanh-tin-cay.md), [M07](./07-grpc-contract-va-giao-tiep-dong-bo.md)
>
> **Liên kết:** [Dossier tiếng Anh: Topic 09](../../learning/09-multitenancy-and-security.md) · [AI cross-cutting](../../ai/cross-cutting.md) · [AI inventory](../../ai/services/inventory.md) · [A4 V1 baseline](../../A4-3B-3.2-V1-Baseline-and-Authorization-Principle-Contract.md) · [A4 decision register](../../A4-3B-3.3-Decision-Register.md)

## 1. Mục tiêu học tập

1. Phân biệt authentication, actor identity, tenant identity, authorization và resource authorization.
2. Trace JWT → tenant/actor context → operation permission → handler/DB enforcement trong Inventory.
3. Giải thích defense-in-depth của Inventory và điểm còn hở/giới hạn.
4. Phân tích lỗ hổng tenancy của Catalog và hệ quả với SaaS multi-tenant.
5. Trình bày đúng trạng thái A4: phần đã triển khai (A4-4B Development/IntegrationTest), phần pending/proposed/deferred, Production blockers.

## 2. Các khái niệm phải tách rời

| Khái niệm | Câu hỏi | nShop hiện tại |
| --- | --- | --- |
| **Authentication** | Principal là ai? Token có hợp lệ không? | Inventory xác thực JWT bearer (issuer/audience/signing key/lifetime); Catalog chưa có auth |
| **Tenant identity** | Request thuộc tenant nào? | Inventory lấy duy nhất từ claim `tenant_id`; Catalog lấy từ request body khi create, update/read không kiểm tra |
| **Actor identity** | Ai thao tác (user/service/system)? | Inventory yêu cầu `actor_kind` + mapped subject claim; fail closed nếu thiếu/sai/trùng |
| **Authorization** | Actor có được phép thực hiện operation không? | Inventory A4-4B operation permission cho 9 RPC; Catalog không có |
| **Resource authorization** | Có được phép trên resource cụ thể (reservation/warehouse/order) không? | Chưa triển khai; D-02/03/04/05... pending. Một số tài liệu KB/Inventory README nhắc AD-12/AD-10/AD-13 là deferred, nhưng A4 baseline/register canonical hiện chỉ định nghĩa AD-07/AD-11/AD-14/AD-15 — cần đối chiếu provenance riêng |
| **Decision record** | Chính sách nào đã được chấp nhận? | A4 baseline/decision register; D-01 approved existing, nhiều D khác pending/proposed/deferred |

### Nguyên tắc bất biến

- **Tenant không được lấy từ request body** cho Inventory; nếu request/payload có tenant thì không được override claim context.
- **Fail closed:** thiếu/sai/trùng claim, thiếu resolver, authority không hợp lệ, permission không map → từ chối, không chạy handler/transaction.
- **Authentication ≠ authorization ≠ business authority:** operation permission không chứng minh quyền sở hữu reservation/warehouse hay quyền workflow nghiệp vụ.

## 3. Inventory: luồng authentication/authorization

```mermaid
sequenceDiagram
  autonumber
  participant C as Client
  participant ASP as ASP.NET Core gRPC endpoint
  participant JWT as JwtBearer middleware
  participant CTX as HttpInventoryTenant/ActorContext
  participant MED as MediatR pipeline
  participant AUTH as AuthorizationBehavior+InventoryAuthorizer
  participant H as Handler
  participant DB as PostgreSQL

  C->>ASP: gRPC call + Authorization metadata
  ASP->>JWT: RequireAuthorization() endpoint
  JWT->>JWT: validate issuer/audience/signing key/lifetime/token
  alt token invalid
    JWT-->>C: Unauthenticated
  else token valid
    JWT->>CTX: principal claims
    CTX->>CTX: validate tenant_id strict + actor_kind + subject
    ASP->>MED: Send(request)
    MED->>AUTH: outermost behavior
    AUTH->>AUTH: map exact request → permission, check actor/tenant/System, exact grant via resolver
    alt denied/invalid/unavailable
      AUTH-->>C: PermissionDenied/Unauthenticated/Unavailable (handler không chạy)
    else allowed
      AUTH->>H: next()
      H->>H: HasValidTenant + validate input
      H->>DB: transaction + tenant-scoped queries/updates
      DB-->>H: result
      H-->>C: response
    end
  end
```

### 3.1 Claim contract và startup policy

- **Tenant claim:** đúng một claim `tenant_id`; GUID canonical 36 ký tự hyphenated `D`, non-zero; hex chấp nhận case-insensitive; không trim whitespace; missing/empty/whitespace/zero/malformed/duplicate (identical hoặc conflicting)/whitespace-padded → `Guid.Empty`. `InventoryTenantContext` trả `Guid.Empty` cho invalid; `AuthorizationBehavior` biến thành `InvalidTenantContext` → gRPC `PermissionDenied` trước resolver/side effect.
- **Actor claim:** đúng một `actor_kind` (`user`/`service`/`system`) và đúng một non-empty mapped subject (`ClaimTypes.NameIdentifier`); lỗi → `Unauthenticated`/fail closed. User/Service cần tenant; System bị từ chối trên tenant-scoped operation.
- **Authority/env:** Development → chỉ Development resolver (mặc định không grants); IntegrationTest → Test resolver (test-only); Production/Staging → yêu cầu Trusted resolver nhưng **không có Trusted resolver nào được implement** → startup bị chặn; resolver thiếu/nhiều/invalid options → fail startup.
- **A4-4B scope:** operation authorization được triển khai cho Development/IntegrationTest; Production authorization **chưa operational** vì thiếu Trusted authority, grant governance, revocation/in-flight semantics, durable audit (AD-07/AD-11/AD-14/AD-15 Production blockers).

### 3.2 Operation permission

Chín permission và request mapping nằm trong `InventoryRequestAuthorizationMap` / `InventoryPermissions`:

- `inventory.balance.read`, `inventory.reservation.read`, `inventory.reservation.reserve`, `inventory.reservation.release`, `inventory.reservation.fulfill`, `inventory.stock.receive`, `inventory.stock.adjust`, `inventory.stock.return`, `inventory.stock.transfer`.
- `AuthorizationBehavior` là outermost MediatR behavior: map exact CLR request type; unmapped request fail closed; System denied; tenant rỗng invalid; gọi `IInventoryAuthorizer` với `TenantExecutionContext`; exact grant `ActorIdentity + TenantId + Permission`; outcome `Allowed/Denied/InvalidContext/Unavailable` map exception/error.
- `InventoryAuthorizer` validate permission defined, timeout/max attempts, retries transient unavailable, kiểm tra exact grant; `InventoryAuthorizationStartupValidator` validate resolver count/authority/environment/timeout/attempts.

## 4. Defense-in-depth trong Inventory

| Layer | Cơ chế | Chặn gì | Giới hạn |
| --- | --- | --- | --- |
| Operation | `AuthorizationBehavior` + permission map + exact grant | Missing/unmapped permission, wrong actor/tenant, System, unavailable | Resource-level/business ownership chưa có; Production authority chưa có |
| Claim/context | Strict tenant/actor extraction | Missing/malformed/duplicate/zero claims | Context không tự chứng minh quyền trên resource cụ thể |
| Handler | `HasValidTenant` + validate input | Empty tenant, invalid quantity/GUID/key | Không thay thế DB filter/lock |
| Repository | Explicit `tenant_id` trong LINQ/raw SQL/advisory lock key | Query thiếu filter, raw SQL cross-tenant | Phụ thuộc kỷ luật code; global filter vẫn cần |
| EF query filter | `HasQueryFilter(e => e.TenantId == _tenantContext.TenantId)` trên 4 entity | Future query quên predicate | Set-based `ExecuteUpdate/Delete/Sql` bypass change tracker; raw SQL explicit predicate bảo vệ chính |
| SaveChanges | `ValidateTrackedChanges` kiểm tra tenant tracked entity; movement immutable | Ghi chéo tenant qua change tracker | Chỉ tracked entries; background/outbox cần xử lý riêng |
| Schema | Composite key/unique index bắt đầu bằng `tenant_id` | Collision natural key giữa tenant | Không thay thế authorization/resource ownership |
| Outbox | Tenant-agnostic table, payload mang `TenantId`; publisher tenant rỗng | Cho phép background publish xuyên tenant | Consumer phải filter tenant; payload không được leak |

**Ghi chú raw SQL:** `FromSqlInterpolated` cho balance/reservation có explicit `tenant_id`; EF global query filter composition over `FromSqlInterpolated` chỉ là Inferred/External, không nên coi là lớp bảo vệ chính. `ExecuteSqlInterpolatedAsync` cho advisory lock **không** được EF filter; bảo vệ bằng tenant là lock key đầu tiên. Test `StockBalanceGetForUpdate...` truyền cùng tenant vào context + repository nên chứng minh cách ly cross-tenant, không chứng minh riêng composition của global filter.

## 5. Catalog: tenancy và security gaps

- **Không có authentication/authorization:** `Catalog.Api` không cấu hình JwtBearer/RequireAuthorization; không có tenant context/actor context.
- **Tenant từ request body:** `CreateProduct`/`CreateCategory` parse `request.TenantId`; update/read không kiểm tra tenant; `ITenancyEntity.TenantId` trên update commands không được set.
- **Read/search không cô lập:** `FindById` filter theo `Id`; `FulltextSearch` query theo `Name` term, không filter `TenantId` hay `Published` (comment `// todo: use filters`); không tenant authorization.
- **Reference validation:** `Product.CategoryId`/`Category.ParentId` không kiểm tra tồn tại/tenant/cycle (KL-44).
- **Hệ quả:** Catalog hiện không đủ an toàn cho SaaS multi-tenant thật; đây là gap hiện trạng, không phải “tenant isolation đã có ở Catalog”.

## 6. A4 decision map — không được tự thay đổi trạng thái

**Đã ghi nhận (Decision-recorded):**

- **D-01:** Inventory owns reservation state/stock invariants — Approved (existing constraint).
- **A4-4B operation authorization:** implemented/verified cho Development/IntegrationTest scope; nine RPC permissions; exact tuple; fail closed.
- **Planned/partial sources:** A4 baseline ghi nhận các test/evidence đã chạy trong A4 closure (UnitTests 184/184, IntegrationTests 162/162 after commit `503bd05`; historical A4-4B `aeb0c340` 145/145). Mission này không chạy lại các test.

**Còn Pending/Proposed/Deferred — không được coi là đã triển khai:**

- D-02 (business lifecycle ownership) Pending; D-03 (reservation resource authorization model) Pending/model-neutral; D-04/D-18 (delegation/workflow identity) Pending joint; D-05 (Release/Fulfill resource auth) Pending; D-06/D-07/D-08/D-15/D-16... Pending hoặc conditional.
- D-09/D-10/D-11/D-12 warehouse boundary/lifecycle/authority Pending/Deferred; D-13 transfer source/destination authorization Pending; D-14/D-21 Proposed principles; D-17 strategy Pending/registry Deferred; D-22 V1 risk acceptance Pending Business+Security.
- **AD-07** Trusted authority/resolver, **AD-11** grant governance, **AD-14** revocation/in-flight, **AD-15** durable audit: **Production blockers** chưa giải quyết. Không có fake Trusted resolver được phép.
- **Provenance note:** một số tài liệu KB/A4 trước đây nhắc AD-10/AD-12/AD-13 như deferred capabilities/workflow limits, nhưng hai tài liệu A4 baseline/register canonical hiện có chỉ định nghĩa AD-07/AD-11/AD-14/AD-15 (và quyết định D-01–D-22). Không dùng AD-10/AD-12/AD-13 làm trạng thái A4 canonical khi chưa đối chiếu nguồn; ghi nhận như audit follow-up.

## 7. Failure scenarios và production perspective

| Kịch bản | Hành vi hiện tại | Hậu quả / bài học |
| --- | --- | --- |
| Token thiếu/sai | Inventory middleware → Unauthenticated; handler/DB không chạy | Test negative JWT/claim matrix |
| Tenant claim malformed/duplicate | Resolve `Guid.Empty` → `InvalidTenantContext` → PermissionDenied trước resolver/side effect | Không fallback request tenant; fail closed |
| Actor System gọi tenant operation | AuthorizationBehavior reject PermissionDenied | System context chỉ dùng cho case không tenant; chưa có path tenant-scoped system (một tài liệu cũ gọi AD-10 là deferred; cần đối chiếu provenance A4) |
| Resolver unavailable/timeout | `InventoryAuthorizer` retry theo max attempts/timeout rồi `AuthorizationUnavailable` → Unavailable | Cần observability/metrics cho auth; hiện chưa có durable audit |
| Production/Staging start không Trusted resolver | Startup validator fail | Chưa thể production; cần AD-07/11/14/15 decisions |
| Catalog bị gọi trái phép/đọc chéo tenant | Không auth/filter tenant; search lộ dữ liệu | Không dùng Catalog cho multi-tenant production khi chưa sửa |
| Service gọi Inventory thay mặt user | Inventory client credential-neutral; caller tự truyền metadata | Cần thiết kế delegation/service identity, authorization, audit; thuộc A4 pending |

## 8. Bài tập và rubric

### Level 1 — Hiểu

1. Phân biệt authentication, authorization, tenant resolution, resource authorization. Cho ví dụ nShop cho từng khái niệm.
2. Giải thích vì sao tenant claim phải lấy từ token chứ không từ request body; nêu 3 loại claim invalid được reject.
3. Vì sao `AuthorizationBehavior` nằm ngoài cùng pipeline? Nếu đặt sau handler thì có nguy cơ gì?

### Level 2 — Phân tích

1. Trace một request Inventory thiếu `tenant_id` claim so với request sai quyền operation. Nêu tầng nào trả status gì, chỗ nào dừng, side effect có xảy ra không.
2. Với Catalog, liệt kê 5 lỗ hổng tenancy/security từ source: nơi tenant lấy từ body, update/read thiếu check, search thiếu filter, reference validation gap, thiếu auth. Nêu impact cụ thể.
3. Đọc A4 baseline/register và lập bảng 9 RPC ↔ permission; phân biệt phần implemented vs production blockers.

### Level 3 — Thiết kế

1. Thiết kế tenant isolation cho Catalog tương đương Inventory: authentication/JWT claims, tenant context, EF/query filter hoặc repository predicate, search tenant + published filter, write validation, tests. Nêu migration/backfill tenant và tác động client contract.
2. Thiết kế service-to-service authentication/delegation cho `Orders → Inventory` (trusted authority, actor identity, tenant mapping, grants, revocation, audit). Chỉ rõ phần nào cần quyết định A4 D/AD nào và tiêu chí production.

### Level 4 — Chuyển giao

1. Một SaaS có shared schema + `tenant_id`, cần thêm custom domain và tenant-specific admin roles. Thiết kế routing tenant, JWT claim contract, authorization model (operation vs resource), và kiểm thử isolation; nêu khi nào nên tách database theo tenant.
2. Thiết kế cơ chế authorization fail-closed cho hệ thống có cả user/service/background job mà vẫn audit/revocation được; so sánh policy engine vs code-based permission map và bảo vệ lựa chọn.

### Rubric

Dùng rubric chung [Learning roadmap §5](../learning-roadmap.md). Điểm tối thiểu: Level 1 tách đúng 4 khái niệm; Level 2 trace đúng tầng/status và nêu đủ gap Catalog/Inventory; Level 3 thiết kế isolation/delegation có migration/test/production condition; Level 4 nhận diện khi nào shared DB không còn phù hợp.

## 9. Tự kiểm tra nhanh

- [ ] Tôi trace được JWT → tenant/actor → authorization → handler → DB.
- [ ] Tôi biết exact grant tuple và 9 permissions.
- [ ] Tôi nêu đúng Production blockers và deferred capabilities theo A4.
- [ ] Tôi nêu được 5 gap tenancy/security của Catalog.
- [ ] Tôi đã ghi kết quả bài tập vào [`progress-and-mastery.md`](../progress-and-mastery.md).
