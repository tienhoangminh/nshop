# Module 12 — System design, trade-offs và tiến hóa nShop

> **Mức:** L1 — Core capstone · **Trạng thái:** Synthesis Source-verified + Decision-recorded; các đề xuất tương lai là Proposed/Assumption · **Cập nhật:** 2026-12-15
>
> **Mandatory prerequisites:** M01–M11
>
> **Recommended background:** Kinh nghiệm backend thực tế; kiến thức capacity/cost/SLO cơ bản; đã hoàn thành ít nhất một bài thiết kế ở module trước
>
> **Liên kết:** [Architecture map](../architecture-learning-map.md) · [Learning roadmap](../learning-roadmap.md) · [Dossier tiếng Anh: Topic 08](../../learning/08-architecture-styles-compared.md) · [Topic 12](../../learning/12-technical-debt-and-trade-offs.md) · [AI known-limitations](../../ai/known-limitations.md) · [A4 decision register](../../A4-3B-3.3-Decision-Register.md)

## 1. Mục tiêu học tập

1. Ra quyết định kiến trúc dựa trên requirement/constraint thay vì xu hướng công nghệ.
2. So sánh monolith, modular monolith, microservices; sync vs async; shared DB vs DB-per-service; event sourcing vs state; outbox vs relay/direct; pessimistic vs optimistic concurrency.
3. Phân tích trade-off của nShop hiện tại và đề xuất tiến hóa có điều kiện từ 10K → 100K → 1M tenant với giả định rõ ràng.
4. Đọc/ưu tiên technical debt từ KL registry và A4 decisions mà không phá trạng thái quyết định.
5. Thiết kế một capability mới end-to-end và bảo vệ quyết định trước phản biện.

## 2. Tư duy system design: từ requirement đến quyết định

Trước khi chọn công nghệ, trả lời:

1. **Business capability & invariant:** điều gì bắt buộc luôn đúng? (ví dụ không oversell tồn kho, không mất event đã commit, tenant isolation)
2. **Workload & scale:** read/write ratio, QPS, kích thước dữ liệu/tenant, peak/burst, latency/SLA, số tenant và phân bố tenant.
3. **Consistency & availability:** cần strong hay eventual? read-your-write? được phép mất/trùng gì? recovery RPO/RTO?
4. **Boundary & ownership:** ai sở hữu dữ liệu/decision? có cần join/transaction xuyên boundary?
5. **Team & operations:** số team, kinh nghiệm vận hành, CI/CD, on-call, chi phí cloud, thời hạn.
6. **Failure mode:** nếu từng thành phần chết/chậm/partition thì behavior và recovery ra sao?

```mermaid
flowchart TD
  S[Bắt đầu từ business capability + invariant] --> Q1{Cần transaction mạnh trên nhiều dữ liệu liên quan?}
  Q1 -->|Có, cùng boundary| M[Modular monolith / một service + transaction DB]
  Q1 -->|Có, xuyên boundary| SAGA[Saga/coordination + idempotency/outbox, tránh 2PC nếu có thể]
  Q1 -->|Không, chấp nhận eventual| EV[Async event/message + consumer idempotent]
  EV --> Q2{Cần audit/replay read model?}
  Q2 -->|Có| ES[Event sourcing + projection]
  Q2 -->|Không| STATE[State-based + outbox nếu cần publish]
  ES --> Q3{Cần scale team/deploy độc lập?}
  STATE --> Q3
  M --> Q3
  SAGA --> Q3
  Q3 -->|Chưa, team nhỏ| KEEP[Giữ modular monolith, boundary rõ]
  Q3 -->|Có, pain thực tế| MS[Extract service theo bounded context + contract/observability]
```

## 3. Các so sánh kiến trúc cốt lõi

### 3.1 Monolith vs Modular Monolith vs Microservices

| Tiêu chí | Monolith | Modular monolith | Microservices |
| --- | --- | --- | --- |
| Boundary | Thường mờ/theo layer | Module/bounded context rõ, deploy chung | Service/deploy/data độc lập |
| Transaction | Đơn giản, local | Local trong module; cross-module cần thiết kế | Distributed transaction/saga, eventual consistency |
| Deploy/scale | Một đơn vị | Một đơn vị nhưng module tách được sau | Scale/deploy độc lập nhưng vận hành phức tạp |
| Chi phí | Thấp ban đầu | Trung bình, dễ tiến hóa | Cao: network, service discovery, observability, versioning, on-call |
| Phù hợp | MVP/team nhỏ/domain chưa rõ | SaaS nhiều module, team vừa, cần boundary nhưng chưa cần scale độc lập | Nhiều team, scale/deploy độc lập thực sự, boundary/contract chín |

**nShop hiện tại:** hai bounded context độc lập ở mức code/project + shared libraries, nhiều deployable process; chưa phải microservices hoàn chỉnh (không service-to-service call, không deployment/CI, không contract governance). Đây là **modular boundaries + distributed-ish async** ở mức học tập. Microservices đầy đủ là **Proposed**.

### 3.2 Sync API vs Async Messaging

| Tiêu chí | Sync (gRPC) | Async (Kafka/event) |
| --- | --- | --- |
| Khi cần kết quả ngay/strong response | Phù hợp | Không phù hợp trực tiếp |
| Coupling thời gian | Caller chờ server; cần timeout/retry | Decouple thời gian; broker buffer |
| Failure | Caller thấy lỗi/timeout; retry có thể duplicate | At-least-once, eventual, cần idempotency/DLQ |
| Vận hành | Đơn giản hơn | Broker, partition, consumer group, lag, DLQ, schema |
| Trong nShop | gRPC command/query Catalog/Inventory | Catalog relay/projection; Inventory outbox; chưa có consumer cho integration events |

**Quy tắc thực tế:** nếu business cần phản hồi ngay và invariant nằm trong một boundary → sync/local transaction; nếu side effect downstream không cần đồng bộ hoặc cần decouple/scale → async + outbox/event + idempotent consumer. Đừng dùng async chỉ vì “microservices”.

### 3.3 Database-per-service vs Shared Database

- **Shared DB:** transaction dễ, ít hạ tầng, nhưng coupling schema/team, khó scale/deploy độc lập, một lỗi ảnh hưởng nhiều context.
- **Database-per-service:** ownership rõ, deploy/scale độc lập, nhưng join/transaction xuyên service phải qua API/event/saga, cần consistency/observability.
- **nShop:** Catalog/Inventory **không share write DB** (EventStoreDB/read stores vs PostgreSQL), nhưng dùng chung hạ tầng Kafka/Aspire và chưa có workflow cross-context. Nếu thêm Orders/Customers, cần quyết định ownership/contract trước khi chọn DB-per-service.

### 3.4 Event Sourcing vs State-Based

- **Event sourcing phù hợp khi:** cần audit/replay, domain có nhiều state transition có ý nghĩa, read models đa dạng, team vận hành được event store/projection/evolution.
- **State-based phù hợp khi:** CRUD/transactional invariant đơn giản, read/write cùng mô hình, cần query linh hoạt/join, team nhỏ.
- **nShop:** Catalog dùng ES/CQRS; Inventory dùng state-based + outbox/ledger movements. Cả hai cùng tồn tại có chủ đích để so sánh; không có câu trả lời “ES luôn tốt hơn”.

### 3.5 Outbox vs Direct Publish vs Event-store Relay

- **Direct publish sau commit:** đơn giản nhưng dual-write mất/ma event.
- **Transactional outbox:** atomic local state + message; thêm bảng/publisher/lease/retention; phù hợp DB transaction + external broker.
- **Event-store relay:** event store là log/outbox tự nhiên; phụ thuộc subscription/relay/timeout; phù hợp Catalog.
- **CDC/Debezium:** đọc transaction log DB → broker; giảm code outbox nhưng vận hành connector/schema/latency; chưa áp dụng nShop (L4).

### 3.6 Pessimistic vs Optimistic Concurrency

Xem Module 05. Nhắc lại: Inventory chọn pessimistic cho invariant tồn kho; Catalog chọn optimistic revision cho stream. Khi contention tăng, đo trước khi đổi: lock wait/deadlock/retry rate, throughput, latency; có thể partition theo key, queue hóa/actor model, hoặc thiết kế lại aggregate/boundary.

## 4. Tiến hóa nShop theo quy mô tenant

**Quan trọng:** không có số đo tải/chi phí trong repo; mọi con số dưới đây là **giả định cần kiểm chứng**, không phải dự báo hay guarantee.

```mermaid
flowchart LR
  P0[Hiện tại: 2 bounded contexts<br/>cho học tập] --> P1[10K tenant<br/>modular monolith/service vừa<br/>DB đơn + index/retention + CI/CD]
  P1 --> P2[100K tenant<br/>scale đọc/search/async<br/>partition/key, cache/read model,<br/>observability/SLO, auth production]
  P2 --> P3[1M tenant<br/>database/sharding/partition strategy,<br/>service tách theo pain, multi-region/DR,<br/>cost/tenant isolation governance]
  P3 -. quyết định dựa trên đo lường, không mặc định .-> MS[Microservices theo capability]
```

| Mốc giả định | Câu hỏi phải đo trước | Ứng viên cải tiến (Proposed, có điều kiện) | Không nên làm sớm |
| --- | --- | --- | --- |
| **10K tenant** | write/read QPS, tenant size, DB CPU/IO, outbox lag, search QPS, release cadence | CI/CD, migration job, retention, index, health/readiness, auth Production plan, sửa KL-03/11/13/18/31/37 | Tách nhiều microservice, multi-region, CDC phức tạp khi chưa có pain đo được |
| **100K tenant** | p95/p99 latency, lock contention, Kafka partition/lag, DB connection pool, search/index size, noisy neighbor | Partition/sharding hoặc read replica, cache có reader + invalidation, async trace, consumer song song, per-tenant rate/fairness | Shared DB không kiểm soát tenant lớn; thêm cache không có invalidation |
| **1M tenant** | cost/tenant, data growth, backup/restore, blast radius, compliance, multi-region RPO/RTO | Multi-tenant isolation tiers, database-per-tenant/large-tenant split, cell-based architecture, service extraction theo bounded context, dedicated search/storage | Coi “microservices” là lời giải duy nhất; bỏ transaction invariant mà chưa có saga/idempotency |

**Nguyên tắc:** tiến hóa theo **pain có bằng chứng**, không theo con số tenant danh nghĩa. Một hệ 1M tenant đọc nhiều có thể vẫn dùng PostgreSQL + read replica/sharding + search tốt nếu boundary/invariant đơn giản; ngược lại 10K tenant với write contention cao có thể cần thiết kế lại lock/partition sớm.

## 5. Technical debt, KL registry và production readiness

- **KL registry** (`ai/known-limitations.md`) là nguồn tập trung cho limitation/risk/dead code. Không restate tất cả trong module; dùng làm input ưu tiên.
- **Phân loại debt:** defect dữ liệu/đúng đắn (KL-11, KL-13, KL-41), reliability/security (KL-03, KL-18, KL-24, KL-33, KL-38; Production authorization bị chặn bởi AD-07/AD-11/AD-14/AD-15, còn KL-45 chỉ resolved trong scope A4-4B Development/IntegrationTest), maintainability/latent (KL-04, KL-28, KL-29, KL-30, KL-42).
- **Thứ tự xử lý nên dựa trên:** tác động đúng dữ liệu/tenant/security → khả năng vận hành/phục hồi → độ lệch read model/observability → maintainability. Không “sửa hết” mọi thứ trước khi có production requirement; nhưng không đánh dấu production-ready khi còn blocker.
- **A4 decisions:** không tự thay đổi status. Production authorization vẫn blocked bởi AD-07/11/14/15; các quyết định resource/ownership/warehouse/result/revocation còn pending/proposed/deferred. Các đề xuất tương lai trong module này không được ghi đè decision register.
- **Production readiness checklist (hiện trạng):**

| Hạng mục | Hiện trạng | Cần cho production |
| --- | --- | --- |
| Auth/security | Inventory JWT + operation auth dev/test; Catalog chưa auth; Production authority/audit/revocation chưa có | Trusted authority, grant governance, revocation, audit; Catalog auth/tenant/contracts; secrets/identity |
| Data/migration | Migration thủ công, chưa retention/auto index, Mongo/ES/Redis gaps | Controlled migration/deploy job, backup/restore, retention, index/mapping governance, replay/rebuild |
| Reliability | Outbox/relay at-least-once; DLQ/quarantine chưa replay tool; timeout/lock chưa tối ưu | Replay/runbooks, lease/timeouts, partition/consumer scaling, failure/load testing |
| Observability | OTel defaults, outbox metrics, health `self` | Async trace propagation, pipeline metrics/lag, dependency/progress health, alert/SLO, audit logs |
| Delivery | Chưa CI/CD/Dockerfile/deploy manifest | CI/CD, artifact/env config, staged rollout/rollback, environment separation |
| Governance | KL/A4 tài liệu có cấu trúc; nhiều gap chưa quyết | Owner/decision, ADR/quyết định cập nhật, KB maintenance/quan sát risk acceptance |

## 6. Capstone: thiết kế một capability mới end-to-end

**Đề bài:** nShop muốn thêm `Orders` với luồng: khách đặt hàng → kiểm tra/giữ tồn kho qua Inventory → lưu order → phát event cho payment/shipping tương lai. Tenant/custom domain/storefront chưa có; hãy thiết kế ở mức kiến trúc có thể bảo vệ.

Bạn phải trả lời tối thiểu:

1. **Boundary/ownership:** `Orders` sở hữu gì? Inventory sở hữu gì? Ai quyết định availability/giữ hàng? Dữ liệu nào lưu ở đâu?
2. **Contract:** gRPC sync hay Kafka async? Request/response/status/idempotency key/versioning/tenant/actor; nếu async cần correlation/saga state.
3. **Consistency:** nếu reserve thành công nhưng create order fail (hoặc ngược lại), compensate ra sao? Outbox/idempotency/retry/timeout? Có cần Saga/Process Manager không?
4. **Concurrency/idempotency:** hai order cùng tranh stock; retry khách/HTTP timeout; idempotency key scope (tenant+customer+key); reservation TTL/release.
5. **Security/tenancy:** JWT/actor/service identity/delegation; operation permission vs resource ownership; A4 decisions nào còn pending/blocker?
6. **Failure/observability:** partial failure, broker down, consumer duplicate, DLQ/replay, metric/trace/log/alert.
7. **Evolution:** bắt đầu modular monolith/new bounded context hay service mới? Data store nào? Khi 10K/100K/1M tenant thì thay đổi gì và cần đo gì?
8. **Trade-offs:** so sánh ít nhất 2 phương án (ví dụ sync gRPC + local saga state vs async events; shared DB vs service DB) và điều kiện chọn.

```mermaid
sequenceDiagram
  autonumber
  participant C as Customer/API
  participant O as Orders (proposed)
  participant I as Inventory (existing)
  participant K as Kafka

  C->>O: CreateOrder (idempotency key, tenant/auth)
  O->>O: validate + tạo order trạng thái Pending/Reserving
  O->>I: ReserveStock (sync gRPC hoặc async command — chọn và biện luận)
  alt reserve thành công
    I-->>O: reservationId
    O->>O: order Confirmed + outbox event
    O->>K: OrderConfirmed event (outbox at-least-once)
  else reserve thất bại/timeout
    I-->>O: lỗi/timeout (không rõ đã reserve chưa)
    O->>O: retry/query reservation bằng idempotency key
    O->>O: order Failed/Compensating nếu cần release
  end
```

**Ghi chú:** sơ đồ trên là **Proposed**, không phải implementation hiện tại. Phải nêu rõ giả định về Inventory API hiện tại (chưa có Reservation expiration/TTL nếu chưa thấy trong repo; reservation workflow/ownership decisions pending A4) và không tự coi các quyết định đó đã được approve.

## 7. Bài tập và rubric

### Level 1 — Hiểu

1. Giải thích 3 lựa chọn monolith/modular/microservices và khi nào mỗi lựa chọn hợp lý.
2. Phân biệt sync vs async, event sourcing vs state-based, outbox vs relay bằng ví dụ nShop.
3. Vì sao không được kết luận “microservices là kiến trúc đúng” khi chưa có requirement/team/scale?

### Level 2 — Phân tích

1. Đọc KL registry và chọn 5 limitation có tác động lớn nhất cho production; phân loại defect/reliability/security/maintainability; giải thích thứ tự ưu tiên.
2. Chỉ ra 3 quyết định kiến trúc trong nShop đang tạo coupling hoặc khó tiến hóa; nêu bằng chứng source/KL và điều kiện thay đổi.
3. Với nShop hiện tại, nếu tăng số tenant 10 lần, dự đoán bottleneck đầu tiên ở Catalog và Inventory; nêu dữ liệu/metric cần đo để xác nhận (không bịa số).

### Level 3 — Thiết kế

1. Hoàn thành capstone `Orders` §6 với đầy đủ boundary, contract, consistency/compensation, idempotency, security, failure/observability và evolution; so sánh 2 phương án và bảo vệ lựa chọn.
2. Thiết kế roadmap tiến hóa nShop 3 giai đoạn (10K/100K/1M tenant) gồm quick wins, investment cần thiết, điều kiện trigger, metric/threshold giả định cần đo, rủi ro và rollback.

### Level 4 — Chuyển giao

1. Một doanh nghiệp khác có 50K tenant, team 8 người, cần thêm storefront/custom domain/payment trong 6 tháng. Hãy thiết kế kiến trúc từ đầu (không sao chép nShop): bounded contexts, data ownership, sync/async, security model, deployment, observability và kiến trúc tổ chức/team; bảo vệ trade-off trước ít nhất 3 phản biện (chi phí, vận hành, security/scale).
2. Thiết kế quy trình ra quyết định kiến trúc (ADR/RFC, tiêu chí, evidence, revisit condition) cho một tổ chức; áp dụng vào một quyết định nShop đang pending (ví dụ resource authorization hoặc warehouse ownership) mà không thay đổi trạng thái A4.

### Rubric capstone (100 điểm)

- **Correctness & invariants (20):** tồn kho/order state, tenant, consistency đúng; không bịa guarantee.
- **Evidence & assumptions (15):** tách rõ source-verified/decision-recorded/proposed/unknown; nêu giả định cần đo.
- **Alternatives & trade-offs (20):** ít nhất 2 phương án có lý do, chi phí, điều kiện chọn; không mặc định công nghệ phức tạp.
- **Failure/recovery (15):** timeout/duplicate/partial failure/compensation/replay/DLQ; idempotency.
- **Security/tenancy (10):** auth/authorization/delegation/tenant isolation; không promote A4 status.
- **Operability/evolution (15):** observability/SLO, deployment/migration, scale 10K–1M, rollback/kế hoạch học tiếp.
- **Clarity/defense (5):** trình bày rõ, trả lời phản biện.

**Đạt yêu cầu:** >= 70 điểm và không có mục Correctness/Security dưới 50%; dưới ngưỡng → làm lại phần yếu, không tuyên bố mastery.

## 8. Tự kiểm tra nhanh

- [ ] Tôi ra quyết định kiến trúc dựa trên requirement/invariant/scale thay vì xu hướng.
- [ ] Tôi so sánh được 6 cặp trade-off cốt lõi với ví dụ nShop.
- [ ] Tôi lập được roadmap 10K/100K/1M tenant với giả định đo lường rõ.
- [ ] Tôi hoàn thành capstone `Orders` và tự chấm theo rubric.
- [ ] Tôi dùng KL/A4 đúng trạng thái và ghi kết quả vào [`progress-and-mastery.md`](../progress-and-mastery.md).
