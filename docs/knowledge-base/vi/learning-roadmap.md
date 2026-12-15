# Learning Roadmap — Lộ trình học nShop

> **Chủ đề:** Thứ tự học theo dependency, phân loại L1–L4, prerequisite graph, mastery rubric · **Cập nhật:** 2026-12-15 · **Trạng thái:** Verified navigation; từng module tự ghi phạm vi evidence.
>
> **Liên kết:** [Bắt đầu tại đây](./README.md) · [Architecture Learning Map](./architecture-learning-map.md) · [Progress & Mastery](./progress-and-mastery.md) · [English evidence dossiers](../learning/README.md)

## 1. Nguyên tắc thiết kế lộ trình

Lộ trình được xây theo **conceptual dependency**, không theo số thứ tự file cũ. Mục tiêu là tiến từ:

1. Hiểu hệ thống và boundary nghiệp vụ.
2. Hiểu write model/event sourcing và read model/projection.
3. Hiểu messaging, consistency, concurrency và reliability.
4. Hiểu contract giao tiếp, security/tenancy, data stores và operations.
5. Hiểu cách kiểm chứng bằng chứng và ra quyết định kiến trúc/system design.

Quy tắc:

- **Mandatory prerequisite** là kiến thức/cơ chế bắt buộc phải hiểu trước để học module hiệu quả.
- **Recommended background** giúp hiểu sâu hơn nhưng không chặn thứ tự.
- Không tạo module riêng cho từng công nghệ nhỏ nếu module lớn hơn đã bao phủ mạch lạc; các công nghệ phụ trợ được giải thích trong ngữ cảnh module chính.
- Nội dung **Proposed/Future** được tách khỏi kiến trúc hiện tại; chỉ đưa vào phần định hướng, không trộn vào flow hiện tại.
- Mỗi module kết thúc bằng bài tập bốn mức **Hiểu → Phân tích → Thiết kế → Chuyển giao** kèm rubric.

## 2. Tổng quan 12 module

| ID | Module | Mức | Mandatory prerequisites | Recommended background | Thành phần nShop chính | Kết quả học tập chính |
| --- | --- | --- | --- | --- | --- | --- |
| **M01** | [Hệ thống nShop và kiến trúc tổng thể](./modules/01-he-thong-nshop-va-kien-truc.md) | **L1** | Không có | Kiến thức .NET/C# cơ bản, HTTP/gRPC, SQL, Docker ở mức tổng quan | Toàn hệ thống, AppHost, project references | Đọc được bức tranh hệ thống, phân biệt hiện tại/một phần/tương lai, hiểu data ownership và workflow overview |
| **M02** | [Event Sourcing, CQRS và EventStoreDB](./modules/02-event-sourcing-cqrs-eventstoredb.md) | **L1** | M01 | DDD/aggregate cơ bản (được giới thiệu trong module) | Catalog aggregates, EventStoreDB, `EventStoreDBRepository` | Hiểu event vs state, stream/revision, optimistic concurrency, replay, event evolution |
| **M03** | [Kafka và giao tiếp bất đồng bộ](./modules/03-kafka-va-giao-tiep-bat-dong-bo.md) | **L1** | M01 | M02; Kafka basic concepts nếu đã biết | Catalog relay, SyncService consumer, Inventory producer | Hiểu topic/partition/consumer group/offset, delivery semantics, retry, DLQ, ordering limitations |
| **M04** | [Projection, idempotency và nhất quán read model](./modules/04-projection-idempotency-va-nhat-quan-read-model.md) | **L1** | M02, M03 | MongoDB/Elasticsearch/Redis ở mức sử dụng; M02 event replay | Catalog SyncService, Mongo/ES/Redis writers, projection classifiers | Hiểu at-least-once projection, idempotency classes, revision guard, partial failure, read-your-write |
| **M05** | [Giao dịch, đồng thời và Idempotent API](./modules/05-giao-dich-dong-thoi-va-idempotent-api.md) | **L1** | M01, M02 | SQL transaction/isolation cơ bản; M03 delivery semantics | Inventory handlers, `StockBalance`, `OperationRequestFingerprint`, EF/PostgreSQL | Hiểu optimistic/pessimistic concurrency, lock ordering, idempotency key/fingerprint, deadlock và retry behavior |
| **M06** | [Transactional Outbox và phát hành tin cậy](./modules/06-transactional-outbox-va-phat-hanh-tin-cay.md) | **L1** | M03, M05 | M01; M02 event-store relay để so sánh | Inventory outbox, `OutboxPublisher`, outbox repository | Hiểu dual-write problem, outbox atomicity, `SKIP LOCKED`, lease/fencing, retry/quarantine, at-least-once |
| **M07** | [gRPC, contract và giao tiếp đồng bộ](./modules/07-grpc-contract-va-giao-tiep-dong-bo.md) | **L1** | M01 | Protobuf/HTTP2 cơ bản; M02/M04 để hiểu query path | `catalog.proto`, `inventory.proto`, Catalog/Inventory API, typed clients | Hiểu Protobuf, unary RPC, generated code, auth metadata, error mapping, deadlines/cancellation, contract evolution |
| **M08** | [Multi-tenancy, bảo mật và ủy quyền](./modules/08-multi-tenancy-bao-mat-va-uy-quyen.md) | **L1** | M01 | M05/M06/M07 khuyến nghị; OAuth2/JWT và EF query filter cơ bản | Inventory JWT/claim contexts/authorization behavior/EF filters; Catalog gaps; A4 baseline/register | Hiểu tenant/actor propagation, fail-closed, A4-4B operation permissions, Production blockers, Catalog security gaps |
| **M09** | [Dữ liệu, lưu trữ, read model, search và cache](./modules/09-du-lieu-luu-tru-read-model-search-cache.md) | **L1** | M02, M04 | M05/M06 (schema, transaction); kiến thức indexing/query cơ bản | PostgreSQL schema, MongoDB collections, Elasticsearch index, Redis cache | Hiểu data ownership, schema/constraint/index, projection sync, eventual consistency, retention/migration gaps |
| **M10** | [Observability, vận hành và phục hồi](./modules/10-observability-van-hanh-va-phuc-hoi.md) | **L2** | M01 | M02–M09 khuyến nghị tùy phần; OpenTelemetry/logging cơ bản | ServiceDefaults/AppDefaults, Aspire, OutboxMetrics, relays, consumer, health checks | Hiểu metrics/logs/traces, signal gaps, failure playbook, recovery/replay/quarantine và operational trade-offs |
| **M11** | [Testing và xác minh bằng chứng](./modules/11-testing-va-xac-minh-bang-chung.md) | **L2** | M01 | M02–M10 khuyến nghị theo phần được kiểm thử; xUnit/Testcontainers cơ bản | 6 test projects, fakes, Testcontainers, verification harnesses | Biết thiết kế test đúng tầng, phân biệt Test-asserted/Runtime-verified, tránh test “pass vì lý do sai”, đọc evidence |
| **M12** | [System design, trade-offs và tiến hóa nShop](./modules/12-system-design-trade-offs-va-tien-hoa.md) | **L1** | M01–M11 | Kinh nghiệm backend thực tế; kiến thức capacity/cost cơ bản | Toàn hệ thống, KL registry, A4 decisions, roadmap evolution | So sánh architecture styles, thiết kế workflow mới, bảo vệ trade-off, lập kế hoạch tiến hóa từ 10K → 100K → 1M tenant (có giả định) |

**Cách đọc bảng:** module L1 là xương sống bắt buộc; L2 là supporting/verification và operations giúp hiểu sâu và vận hành; L3/L4 bên dưới chỉ học chọn lọc hoặc để mở đường tương lai.

## 3. Prerequisite graph

```mermaid
flowchart LR
  M01[01 Hệ thống và kiến trúc] --> M02[02 Event Sourcing & EventStoreDB]
  M01 --> M03[03 Kafka & async messaging]
  M01 --> M05[05 Giao dịch, đồng thời & idempotent API]
  M01 --> M07[07 gRPC & contract]
  M01 --> M08[08 Multi-tenancy, bảo mật & ủy quyền]
  M01 --> M10[10 Observability & vận hành]
  M01 --> M11[11 Testing & xác minh]
  M02 -.-> M03
  M02 --> M04[04 Projection & read model consistency]
  M03 --> M04
  M02 --> M05
  M03 -.-> M05
  M03 --> M06[06 Transactional Outbox]
  M05 --> M06
  M02 --> M09[09 Data stores & read models]
  M04 --> M09
  M05 -.-> M09
  M06 -.-> M09
  M04 -.-> M07
  M02 -.-> M07
  M07 -.-> M08
  M05 -.-> M08
  M06 -.-> M08
  M02 -.-> M10
  M03 -.-> M10
  M04 -.-> M10
  M05 -.-> M10
  M06 -.-> M10
  M07 -.-> M10
  M08 -.-> M10
  M09 -.-> M10
  M02 -.-> M11
  M03 -.-> M11
  M04 -.-> M11
  M05 -.-> M11
  M06 -.-> M11
  M07 -.-> M11
  M08 -.-> M11
  M09 -.-> M11
  M10 -.-> M11
  M01 --> M12[12 System design & tiến hóa]
  M02 --> M12
  M03 --> M12
  M04 --> M12
  M05 --> M12
  M06 --> M12
  M07 --> M12
  M08 --> M12
  M09 --> M12
  M10 --> M12
  M11 --> M12
```

**Quy ước:** mũi tên liền = mandatory prerequisite; mũi tên nét đứt = recommended background. Graph đã được kiểm tra không có cycle; mọi mandatory edge đều đi từ module nhỏ hơn sang module lớn hơn trong thứ tự dưới đây.

### Thứ tự học khuyến nghị

`01 → 02 → 03 → 04 → 05 → 06 → 07 → 08 → 09 → 10 → 11 → 12`

**Lý do thứ tự:**

1. **01** tạo mental model hệ thống, ownership và workflow trước khi đi vào công nghệ.
2. **02** giải thích write model của Catalog: event, stream, revision, replay — đây là nền tảng để hiểu projection (04), concurrency (05) và event evolution.
3. **03** giải thích Kafka/async messaging để hiểu relay, consumer, ordering và failure; đặt trước projection để người học biết message đi qua đường nào trước khi học read model.
4. **04** áp dụng 02 + 03 vào read model: duplicate, ordering, idempotency, partial failure.
5. **05** xây concurrency/transaction/idempotency trên nền event revision và delivery semantics; cần cho outbox.
6. **06** đặt transactional outbox trên nền Kafka (03) + transaction/locks (05), đồng thời so sánh với event-store relay (02).
7. **07** học contract gRPC/Protobuf và request lifecycle, auth metadata, error/deadline; cần trước khi đi sâu security/tenancy.
8. **08** áp dụng request context/JWT/claims/authorization vào Inventory và phân tích khoảng trống Catalog/Production; cần hiểu MediatR behavior và request flow.
9. **09** tổng hợp data ownership, schema, read models, search/cache và vấn đề vận hành dữ liệu.
10. **10** học observability/operations/failure recovery sau khi đã hiểu các pipeline; liên kết signal với failure mode cụ thể.
11. **11** học testing/verification và cách đọc bằng chứng; nên học sau khi có mô hình hành vi để chọn đúng tầng test.
12. **12** là capstone: system design, trade-offs, technical debt, tiến hóa 10K → 100K → 1M tenant và kế hoạch cải tiến; yêu cầu tích hợp toàn bộ kiến thức trước.

> Có thể học M11 sớm hơn nếu người học muốn dùng test để khám phá, nhưng khi đó cần đọc kèm các module liên quan; thứ tự trên tối ưu cho việc hiểu trước rồi kiểm chứng sau.

## 4. Phân loại nội dung L1–L4

### L1 — Core (bắt buộc hiểu sâu)

| Chủ đề / công nghệ | Vì sao L1 | Nơi học |
| --- | --- | --- |
| Architecture boundaries, data ownership, sync/async flow | Xác định toàn bộ cách nShop vận hành | M01 |
| Event Sourcing, CQRS, EventStoreDB streams/revisions/subscriptions | Write model của Catalog; nền của replay/projection/concurrency | M02 |
| Kafka topics/partitions/consumer groups/offsets/delivery semantics | Kênh bất đồng bộ trung tâm giữa relay/SyncService/Inventory | M03 |
| Projection idempotency, revision/ordering, read-model consistency | Quyết định dữ liệu đọc có đúng/cũ/divergent hay không | M04 |
| SQL transactions, pessimistic locking, optimistic revision, idempotent APIs | Đảm bảo invariant tồn kho và retry safety | M05 |
| Transactional Outbox, leases/fencing, retry/quarantine | Đảm bảo inventory events không mất trong dual-write | M06 |
| gRPC/Protobuf, request lifecycle, auth metadata, error/deadline | Hợp đồng giao tiếp chính và cách client/server tương tác | M07 |
| JWT, tenant/actor context, multi-tenancy layers, A4-4B authorization | Ranh giới bảo mật và tenant isolation | M08 |
| Data ownership/schema: EventStoreDB, PostgreSQL, MongoDB, Elasticsearch, Redis | Hiểu dữ liệu nằm ở đâu và đánh đổi consistency | M09 |
| System design, trade-offs, architecture evolution | Mục tiêu cuối: ra quyết định kiến trúc độc lập | M12 |

### L2 — Supporting (đủ sâu để hiểu/hỗ trợ L1)

| Chủ đề / công nghệ | Vì sao L2 | Nơi học |
| --- | --- | --- |
| .NET 8, ASP.NET Core minimal hosting, DI, configuration/options validation | Nền tảng chạy service/worker; cần hiểu ở mức hỗ trợ | M01, M07, M10 |
| MediatR pipeline behaviors, AutoMapper, FluentValidation | Hỗ trợ command/handler/mapping/validation; không phải điểm nhấn kiến trúc | M02, M05, M07 |
| Aspire AppHost, service discovery, connection names/env | Môi trường local/dev orchestration; không phải production platform | M01, M10 |
| OpenTelemetry logs/metrics/traces, health checks, investigation playbooks | Vận hành, phát hiện và điều tra failure | M10 |
| xUnit, Testcontainers, fakes/DispatchProxy, verification harnesses | Xác minh hành vi và hiểu giới hạn bằng chứng | M11 |
| MongoDB/Elasticsearch/Redis client usage, query/index fundamentals | Cần để hiểu read model, search và cache | M04, M09 |
| Retry/backoff, DLQ, quarantine, failure classification | Cần để hiểu reliability nhưng gắn với từng pipeline | M03, M04, M06, M10 |
| gRPC clients/contracts, typed client registration | Cần để hiểu integration/contract | M07 |
| Git/source evidence discipline, KL registry, A4 decision reading | Cần để học và bảo trì KB đúng | M01, M11, M12 |

### L3 — Advanced (chọn lọc, khi troubleshoot/scalability/production)

| Chủ đề | Vì sao L3 / khi nào cần | Nơi học / hướng dẫn |
| --- | --- | --- |
| Outbox lease vs Kafka timeout, multi-replica fencing, clock skew | Chỉ quan trọng khi chạy nhiều replica hoặc broker outage kéo dài | M06, M10 |
| Kafka partition sizing, ordering key design, rebalance/backpressure | Cần khi mở rộng throughput hoặc có consumer thật; hiện repo chưa có consumer `inventory.events`/`catalog` | M03, M10, M12 |
| Distributed tracing propagation qua event store/outbox/Kafka | Cần khi vận hành production, debug cross-hop latency | M10 |
| Projection replay, revision guards, snapshotting | Cần khi read model rebuild/scale hoặc sửa defect KL-11/KL-13 | M02, M04, M12 |
| Event evolution/schema compatibility | Cần khi thay đổi persisted event contract | M02, M07, M09 |
| Lock contention, deadlock forensics, query/index performance | Cần khi tải tăng hoặc có deadlock/timeout | M05, M09, M12 |
| Security production hardening: Trusted authority, grant governance, revocation, audit | Bắt buộc trước Production activation nhưng hiện chưa implement | M08, M12 |
| CI/CD, deployment topology, SLO/alerting | Chưa có trong repo; cần cho production vận hành | M10, M12 |
| Load/capacity modeling 10K–100K–1M tenants | Dùng giả định rõ ràng, không bịa số đo; phục vụ thiết kế | M12 |

### L4 — Future (overview/deferred, không đưa vào main path)

| Chủ đề / năng lực | Trạng thái | Vì sao defer |
| --- | --- | --- |
| Tenant registration, storefront, template store | Chưa implement | Không có domain/service trong repo; chỉ là định hướng sản phẩm |
| Custom domains, host routing, tenant resolution pipeline | Mới có abstraction chưa dùng | Chưa nối vào API flow; cần quyết định tenant/product |
| Orders, customers, payments | Chưa implement | Không có bounded context/source evidence; cần thiết kế nghiệp vụ trước |
| Warehouse aggregate/lifecycle/ownership | Chưa implement; D-08–D-13 pending | A4 register giữ trạng thái Pending/Deferred; không được giả định đã có |
| Resource-level/result authorization, revocation, durable audit, service-to-tenant mapping | Pending/Proposed/Deferred theo A4 | Chỉ nêu bức tranh và dependency; module 08/12 dùng làm bài thiết kế |
| Kafka schema registry, Debezium/CDC, stream processing | Chưa áp dụng | Không có implementation; có thể học như hướng nâng cấp có điều kiện |
| Multi-region, service mesh, Kubernetes/cloud deployment, database-per-service thực sự | Chưa áp dụng | Cần deployment/capacity evidence; đề xuất khi thiết kế tương lai |

## 5. Cấu trúc module và rubric tổng quát

Mỗi module trong `vi/modules/` có các phần:

1. Metadata, mức L, prerequisite, nguồn chính và liên kết dossier tiếng Anh.
2. Mental model / “What & Why”.
3. Cơ chế / “How it works”.
4. nShop application / flow / diagram / source paths.
5. Design decisions, limitations, production perspective.
6. Failure scenarios & recovery.
7. Bài tập bốn mức và rubric đánh giá.

**Thang mastery dùng chung:**

| Mức | Tên | Bằng chứng cần có khi tự đánh giá |
| --- | --- | --- |
| 0 | Not yet | Chưa giải thích đúng khái niệm/flow |
| 1 | Hiểu | Giải thích đúng khái niệm, mục đích, terminology bằng lời của mình; không cần copy tài liệu |
| 2 | Phân tích | Trace đúng source/flow, dự đoán behavior khi duplicate/failure/concurrency, chỉ đúng limitation và trade-off |
| 3 | Thiết kế | Đề xuất giải pháp độc lập, so sánh ít nhất 2 lựa chọn, nêu trade-off, failure behavior, vận hành và điều kiện áp dụng |
| 4 | Chuyển giao | Áp dụng đúng sang bài toán mới chưa có trong nShop, nhận diện khi nào không nên dùng cách của nShop, bảo vệ quyết định trước phản biện |

**Rubric chung (100 điểm) cho bài tập Thiết kế/Chuyển giao:**

- **Correctness (25):** đúng invariant, đúng consistency/transaction/tenant assumptions.
- **Evidence & assumptions (15):** tách rõ điều đã kiểm chứng với giả định; không bịa số liệu.
- **Trade-offs & alternatives (20):** so sánh lựa chọn, nêu điều kiện thay đổi quyết định.
- **Failure & recovery (15):** duplicate, partial failure, retry, DLQ/outbox, idempotency, observability.
- **Security & multi-tenancy (10):** authentication/authorization/tenant isolation boundary.
- **Operability & evolution (10):** migration, deployment, monitoring, cost, khi nào nên đơn giản hóa.
- **Clarity & defense (5):** trình bày rõ, trả lời được phản biện.

**Quy tắc đánh giá:** tài liệu đã đọc/đã hiểu ≠ mastery. Chỉ ghi mức mastery khi có sản phẩm bài tập (ghi chú, diagram, thiết kế, code minh họa trên giấy) và tự đánh giá/được tutor đánh giá theo rubric trong [`progress-and-mastery.md`](./progress-and-mastery.md).

## 6. Chủ đề thiếu, defer hoặc loại khỏi phạm vi chính

- **Business domains chưa có:** tenant onboarding, storefront, custom domain, template store, orders, customers, payments — chỉ mô tả ở mức định hướng, không dạy như implemented.
- **Production operations chưa có evidence:** CI/CD, deployment topology, cloud/Kubernetes, SRE/SLO, capacity benchmark — đưa vào bài thiết kế tương lai với giả định rõ ràng.
- **Công nghệ chưa dùng:** Debezium/CDC, schema registry, service mesh, API gateway, multi-region — chỉ nêu trong bảng L4 và bài thiết kế nâng cấp.
- **Không tạo module riêng cho:** AutoMapper, FluentValidation, MediatR, xUnit, Docker, Aspire, Redis… vì chúng là supporting concepts đã được giải thích trong ngữ cảnh module chính; tránh KB biến thành bách khoa toàn thư rời rạc.

## 7. Điều kiện hoàn thành lộ trình

Một người học được coi là **đã hoàn thành tài liệu** khi đọc hết module và làm bài tập; chỉ coi là **có năng lực độc lập** khi:

1. Không cần nhìn tài liệu vẫn vẽ và giải thích được architecture map, Catalog flow, Inventory flow và failure flow.
2. Trace được một thay đổi từ source tới behavior/evidence và chỉ ra đúng limitation/trade-off.
3. Thiết kế được một capability mới (ví dụ `Orders` gọi Inventory reserve) với contract, transaction, idempotency, tenancy, failure/recovery, observability và kế hoạch tiến hóa.
4. Phản biện được đề xuất “dùng microservices/outbox/event sourcing mặc định” bằng lựa chọn đơn giản hơn và điều kiện áp dụng cụ thể.
5. Ghi lại đầy đủ bài tập/rubric trong [`progress-and-mastery.md`](./progress-and-mastery.md), phân biệt rõ điều đã hiểu với điều còn Unknown.
