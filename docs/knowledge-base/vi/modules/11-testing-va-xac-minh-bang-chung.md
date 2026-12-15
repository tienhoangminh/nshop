# Module 11 — Testing và xác minh bằng chứng

> **Mức:** L2 — Supporting · **Trạng thái:** Source-verified; số liệu thực thi là hồ sơ lịch sử/A4, **không chạy lại trong mission này** · **Cập nhật:** 2026-12-15
>
> **Mandatory prerequisites:** [M01 — Hệ thống nShop](./01-he-thong-nshop-va-kien-truc.md)
>
> **Recommended background:** M02–M10 tùy phần được kiểm thử; xUnit/Testcontainers/fakes cơ bản
>
> **Liên kết:** [Dossier tiếng Anh: Topic 11](../../learning/11-testing-with-real-infrastructure.md) · [AI build-test-run](../../ai/build-test-run.md) · [AI services inventory](../../ai/services/inventory.md) · [AI services catalog-write](../../ai/services/catalog-write.md)

## 1. Mục tiêu học tập

1. Phân biệt test tầng unit/component/integration/runtime harness và loại bằng chứng chúng tạo ra.
2. Đọc đúng inventory test của nShop, hiểu số liệu nào là source-derived, historical, hay A4-recorded.
3. Nhận diện test “pass vì lý do sai”, giới hạn fake/in-process harness và giá trị của real infrastructure.
4. Thiết kế test matrix cho concurrency, transaction/outbox, projection idempotency, auth/tenant và contract.
5. Phân biệt **documentation complete**, **exercise complete**, **demonstrated mastery**, **production readiness**.

## 2. Các tầng kiểm chứng trong nShop

```mermaid
flowchart LR
  U[Unit tests<br/>domain/handler/fingerprint/auth logic] --> F[Fakes/DispatchProxy<br/>in-memory repositories, fake producer/consumer]
  F --> H[In-process harness<br/>production code + fake network stores]
  H --> I[Integration tests<br/>Testcontainers PostgreSQL/KurrentDB/MongoDB]
  I --> R[Real infrastructure / runtime<br/>broker, real deployment, load]
  style R stroke-dasharray: 5 5
```

| Loại | Ví dụ trong nShop | Chứng minh được | Không chứng minh |
| --- | --- | --- | --- |
| Unit test | Inventory domain invariant, handler logic với in-memory repositories, fingerprint canonicalization; Security value objects | Logic/invariant cục bộ | Lock PostgreSQL thật, transaction rollback thật, broker behavior |
| Non-Docker fake test | Catalog SyncService worker với fake consumer/producer/Mongo/Redis; CatalogApiMapping; CategoryDataIntegrity (fake repo/AutoMapper/JSON) | Logic mapping/classification/decision | Infrastructure thật, serialization mạng, container |
| Testcontainers integration | Inventory integration PostgreSQL; Catalog KurrentDB tests; Catalog MongoDb tests | Behavior với DB/EventStore/Mongo thật (khi chạy) | Broker Kafka thật (không có test Kafka container dùng thực tế), production deploy |
| In-process harness | `tools/verification/topic-01-projection`, topic-03-consumer, topic-05-outbox, topic-10-observability | Tái hiện defect/logic với production code + fakes có kiểm soát | Real network/DB/broker semantics |
| Real runtime/load/chaos | Chưa có trong repo/production evidence | End-to-end thực tế | Vẫn không tự động chứng minh mọi invariant/tenant/scale |

### Inventory test/evidence hiện tại (theo hồ sơ, không phải lần chạy mới)

- **Source-derived counters:** Inventory UnitTests 154 attributes / 184 cases (gồm 17 cases từ MemberData: 9 mapping + 8 authority-policy rejected combinations); Inventory IntegrationTests 142 attributes / 162 cases (7 classes dùng `postgres:16-alpine` Testcontainer, 3 class non-DB không collection); Catalog SyncService 47/56; Catalog Integration 40/53 total (33/46 non-Docker, 7 KurrentDB Docker); Catalog MongoDb 11/11; Security 24/28.
- **Historical 2026-12-14 Phase 3:** non-Docker 188 executions pass (58 Inventory Unit + 56 Sync + 42 Catalog non-Docker + 4 CategoryData + 28 Security); Docker suites chưa chạy trong phiên đó.
- **A4-recorded:** A4-4B historical commit `aeb0c340`: Inventory UnitTests 184/184, IntegrationTests 145/145; latest accepted closure after tenant uniqueness hardening commit `503bd05`: UnitTests 184/184, IntegrationTests 162/162 including Docker/Testcontainers. Mission này **không rerun** builds/tests; xem [AI build-test-run](../../ai/build-test-run.md) cho lệnh và caveat môi trường NuGet/Docker.

## 3. Kỹ thuật test quan trọng của nShop

### 3.1 Test transaction/outbox thật

Thay vì mock repository (chỉ chứng minh handler gọi hàm), integration test dùng PostgreSQL container, tạo trigger trên bảng để inject failure đúng thời điểm (ví dụ sau khi insert outbox/ack update) rồi kiểm tra transaction rollback cả business state + outbox. Đây là cách chứng minh **atomicity thật** của transaction.

```mermaid
sequenceDiagram
  autonumber
  participant T as Integration test
  participant DB as PostgreSQL container
  participant H as Handler
  participant TR as Trigger

  T->>DB: migrate + tạo trigger inject failure
  T->>H: gọi operation
  H->>DB: BEGIN, update state, insert outbox
  DB->>TR: trigger throws sau outbox/update
  TR-->>H: exception
  H-->>T: failure
  T->>DB: kiểm tra rollback: không có state/outbox/movement rác
```

### 3.2 Concurrency/transaction test

- Dùng barrier/start-gate để buộc nhiều request chạm cùng thời điểm (ví dụ hai reserve cùng key hoặc opposing transfers).
- Kiểm tra outcome + DB state + số movement/event; test deadlock-freedom chỉ là Test-asserted cho kịch bản cụ thể, không chứng minh mọi lock-order tương lai.
- Test idempotency replay/conflict: same key/payload → replay; different payload → conflict; verify side effect count = 1.

### 3.3 Auth/tenant test

- `InventoryTestAuthenticationHandler` cho fake-auth gRPC tests; `RealJwtInventoryGrpcTests` chạy local HTTPS OIDC issuer/real JwtBearer pipeline cho signature/issuer/audience/lifetime/claim failures.
- Matrix invalid tenant claims (missing/empty/whitespace/zero/malformed/duplicate identical/conflicting/whitespace-padded) → fail closed trước resolver/handler/side effect.
- Startup fail-closed tests cho environment/authority resolver policy.

### 3.4 Fakes/DispatchProxy và test “pass vì lý do sai”

- SyncService worker tests dùng `DispatchProxy` fake cho `IConsumer`, `IProducer`, `IMediator`, `IMongoClient`,... để test commit-after-success, retry/DLQ/envelope/classification.
- **KL-35:** test `Mongo_failure_propagates_from_the_read_model_handler` pass vì stream ID `"test-key"` fail metadata validation (`InvalidDataException`) trước khi chạm Mongo proxy, và `maxAttempts=1` che category. Đây là ví dụ phải đọc test assertion, không chỉ đọc “pass”.
- `Testcontainers.Kafka` và `Testcontainers.MongoDb` được reference trong `nShop.Catalog.IntegrationTests.csproj` nhưng project đó không dùng container Kafka/Mongo; **không có test Kafka broker thật** trong repo. `Testcontainers.MongoDb` vẫn được dùng thực tế trong `Tests/nShop.Catalog.MongoDb.IntegrationTests/MongoDbRootCreationFixture.cs` (xem bảng §2).

### 3.5 Harness

Harness nằm dưới `docs/knowledge-base/tools/verification/` (không thuộc solution/test projects) chạy production code với fake network/broker; dùng để tái hiện defect/logic khó test bằng unit hoặc chưa có Docker. Harness **không phải bằng chứng real-infrastructure** và không thay integration/E2E test; kết quả harness lịch sử: projection 15/15, consumer 4/4, outbox 7/7, observability 2/2 (không chạy lại trong mission này).

```mermaid
flowchart TD
  A[Cần kiểm chứng behavior] --> B{Behavior phụ thuộc DB/broker/EventStore thật?}
  B -->|Không, logic thuần/handler| C[Unit test]
  B -->|Có, transaction/lock/container| D[Integration Testcontainers]
  B -->|Cần tái hiện production code + fake network| E[In-process harness]
  B -->|Cần chứng minh production topology/scale| F[Real env/load/chaos - chưa có]
  D --> G{Có cần fake để tăng tốc?}
  G -->|Có| E
  G -->|Không| H[Test SQL/behavior thật]
```

## 4. Evidence discipline: đọc kết quả test đúng cách

- **Test-asserted:** test tồn tại và assert behavior; không có nghĩa test đã chạy trong phiên hiện tại. Ghi rõ file/test và ngày/commit nếu có runtime evidence.
- **Runtime-verified:** phải ghi ngày, lệnh, commit, scope (unit/integration/harness/real infra). Không biến historical run thành hiện tại.
- **Known limitation vs test:** test hiện tại còn thiếu coverage quan trọng (release/fulfill retry, Kafka partitioning/ordering, real Mongo update path KL-11, tenant isolation Catalog, production auth). Một suite pass không phủ hết các gap này.
- **Flaky/environment:** build có thể fail NU1100 do NuGet source mapping; Docker unavailable làm integration test không start; cần isolated nuget.config và Docker theo [AI build-test-run](../../ai/build-test-run.md).

## 5. Thiết kế test cho thay đổi mới

Khi thêm một capability/feature, tối thiểu lập test matrix:

| Câu hỏi | Test cần có |
| --- | --- |
| Invariant/domain rule | Unit test cho happy/edge/invalid; property test nếu có công thức/quantities |
| Handler + transaction + outbox | Integration test PostgreSQL: rollback, commit, duplicate key, lease/fence nếu liên quan |
| Retry/idempotency | Same key/payload vs different payload; concurrent requests; response replay |
| Projection/consumer | Duplicate/out-of-order/partial failure/DLQ/commit; fake + real store nếu cần |
| Auth/tenant | Invalid claims matrix; wrong permission/tenant/System; no side effect tests; startup policy |
| Contract | Proto/mapping/version compatibility; error status; client/deadline/cancellation |
| Observability | Metrics/log correlation; gauge/health behavior; no sensitive payload leak |
| Failure/recovery | Trigger injection/outage/quarantine/replay; verify recovery path |

**Không dùng mock quá mức cho điều cần chứng minh.** Ví dụ: chứng minh transaction rollback cần real DB/transaction; chứng minh lock ordering/deadlock cần PostgreSQL thật; chứng minh Kafka ordering cần broker thật hoặc harness giới hạn nhãn rõ là mô phỏng.

## 6. Bài tập và rubric

### Level 1 — Hiểu

1. Phân biệt unit test, fake test, integration Testcontainers, in-process harness, real runtime test. Mỗi loại cho biết gì/không cho biết gì?
2. Vì sao test “pass” có thể là pass vì lý do sai? Minh họa bằng KL-35.
3. Số liệu 188, 184/184, 162/162, 145/145 khác nhau ở ngày/commit/scope nào?

### Level 2 — Phân tích

1. Đọc `InventoryIntegrationTests`/OutboxPublisherTests: trace cách trigger inject failure chứng minh atomicity mà không mock repository. Chỉ ra phần nào vẫn là Test-asserted giả định.
2. Với KL-11 (`ProductUpdatedEvent` vào Mongo), giải thích vì sao test hiện tại không phát hiện; đề xuất test mới tối thiểu (unit/projection/integration).
3. Kiểm tra test claims/auth hiện có; liệt kê 3 negative case chưa được cover hoặc chỉ assert bề mặt.

### Level 3 — Thiết kế

1. Thiết kế test plan cho tính năng `Orders` gọi Inventory reserve (gồm retry/duplicate/timeout/tenant/permission/compensation). Nêu tầng test, dữ liệu, tooling, acceptance criteria.
2. Thiết kế chiến lược test cho projection MongoDB/Elasticsearch/Redis chịu duplicate/out-of-order/partial failure, gồm deterministic failure injection, assertion state/revision, test “pass vì lý do sai” prevention.

### Level 4 — Chuyển giao

1. Một hệ thống có 6 test projects, nhiều service và môi trường CI không có Docker. Thiết kế test pyramid + contract tests + staging verification + evidence policy; giải thích trade-off tốc độ/độ tin cậy/chi phí.
2. Thiết kế cách đánh giá “đã đủ bằng chứng production” cho một thay đổi transaction/outbox: liệt kê test bắt buộc, metrics/SLO, load/chaos, migration/rehearsal, rollback và tiêu chí không được tuyên bố khi thiếu.

### Rubric

Dùng rubric chung [Learning roadmap §5](../learning-roadmap.md). Điểm tối thiểu: Level 1 phân biệt đúng evidence levels/counts; Level 2 trace đúng test và gap; Level 3 test plan đầy đủ tầng/negative/failure; Level 4 phân biệt rõ evidence với production readiness.

## 7. Tự kiểm tra nhanh

- [ ] Tôi phân biệt được 5 loại kiểm chứng và phạm vi bằng chứng.
- [ ] Tôi giải thích được KL-35 và các test còn thiếu lớn.
- [ ] Tôi biết vì sao harness không thay integration/E2E thật.
- [ ] Tôi biết số liệu test nào là historical/A4/source-derived.
- [ ] Tôi đã ghi kết quả bài tập vào [`progress-and-mastery.md`](../progress-and-mastery.md).
