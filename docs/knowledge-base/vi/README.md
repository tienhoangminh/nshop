# nShop Engineering Knowledge Base — Bắt đầu tại đây

> **Chủ đề:** Điểm vào chính cho lộ trình học kỹ thuật nShop · **Cập nhật:** 2026-12-15 (Mission KB & Learning Roadmap) · **Trạng thái:** Verified navigation; nội dung từng module có phạm vi bằng chứng riêng.
>
> **Ngôn ngữ:** Tài liệu học chính viết bằng tiếng Việt; thuật ngữ kỹ thuật chuẩn được giữ bằng tiếng Anh khi cần. Các dossier tiếng Anh trong [`../learning/`](../learning/README.md) và [`../ai/`](../ai/README.md) được giữ lại làm nguồn đối chiếu chuyên sâu, không thay thế lộ trình tiếng Việt này.

## 1. Mục tiêu của Knowledge Base

Knowledge Base này giúp người học:

1. Hiểu nShop như một **hệ thống hoàn chỉnh**, không phải tập hợp công nghệ rời rạc.
2. Hiểu các công nghệ và cơ chế đang thực sự được dùng trong nShop, từ nguyên lý đến cách triển khai.
3. Truy vết các workflow nghiệp vụ và kỹ thuật từ đầu đến cuối.
4. Nhận diện giới hạn, failure mode, trade-off và khoảng trống so với production.
5. Tự phân tích, thiết kế, bảo vệ quyết định kiến trúc và chuyển giao kiến thức sang bài toán mới.

Mỗi module trả lời năm câu hỏi:

- **What?** Khái niệm chính xác là gì? Mental model đúng là gì?
- **Why?** Nó giải quyết vấn đề gì? Nếu không có thì sao?
- **How?** Cơ chế bên trong hoạt động thế nào?
- **nShop dùng thế nào?** Triển khai ở đâu, workflow nào, quyết định nào?
- **Can I use it independently?** Có thể thiết kế, phản biện và áp dụng vào bài toán mới không?

> Đọc xong tài liệu **không đồng nghĩa** với đã thành thạo. Mastery chỉ được đánh giá qua bài tập và sản phẩm lập luận/thiết kế của người học. Xem [`progress-and-mastery.md`](./progress-and-mastery.md).

## 2. Thứ tự sử dụng

1. Đọc [`architecture-learning-map.md`](./architecture-learning-map.md) để có bức tranh hệ thống trước khi đi vào công nghệ.
2. Đọc [`learning-roadmap.md`](./learning-roadmap.md) để hiểu dependency, mức ưu tiên L1–L4 và thứ tự module.
3. Học theo thứ tự module trong roadmap:
   - [`01-he-thong-nshop-va-kien-truc.md`](./modules/01-he-thong-nshop-va-kien-truc.md)
   - [`02-event-sourcing-cqrs-eventstoredb.md`](./modules/02-event-sourcing-cqrs-eventstoredb.md)
   - [`03-kafka-va-giao-tiep-bat-dong-bo.md`](./modules/03-kafka-va-giao-tiep-bat-dong-bo.md)
   - [`04-projection-idempotency-va-nhat-quan-read-model.md`](./modules/04-projection-idempotency-va-nhat-quan-read-model.md)
   - [`05-giao-dich-dong-thoi-va-idempotent-api.md`](./modules/05-giao-dich-dong-thoi-va-idempotent-api.md)
   - [`06-transactional-outbox-va-phat-hanh-tin-cay.md`](./modules/06-transactional-outbox-va-phat-hanh-tin-cay.md)
   - [`07-grpc-contract-va-giao-tiep-dong-bo.md`](./modules/07-grpc-contract-va-giao-tiep-dong-bo.md)
   - [`08-multi-tenancy-bao-mat-va-uy-quyen.md`](./modules/08-multi-tenancy-bao-mat-va-uy-quyen.md)
   - [`09-du-lieu-luu-tru-read-model-search-cache.md`](./modules/09-du-lieu-luu-tru-read-model-search-cache.md)
   - [`10-observability-van-hanh-va-phuc-hoi.md`](./modules/10-observability-van-hanh-va-phuc-hoi.md)
   - [`11-testing-va-xac-minh-bang-chung.md`](./modules/11-testing-va-xac-minh-bang-chung.md)
   - [`12-system-design-trade-offs-va-tien-hoa.md`](./modules/12-system-design-trade-offs-va-tien-hoa.md)
4. Làm bài tập theo bốn mức **Hiểu → Phân tích → Thiết kế → Chuyển giao**, tự đánh giá bằng rubric trong từng module, ghi lại vào [`progress-and-mastery.md`](./progress-and-mastery.md).
5. Dùng [`ai-tutor-guide.md`](./ai-tutor-guide.md) khi muốn học cùng AI tutor; dùng [`maintenance-and-validation.md`](./maintenance-and-validation.md) khi cập nhật KB.

## 3. Quy ước bằng chứng

Mission sử dụng các nhãn sau; ánh xạ với bảng nhãn chi tiết trong [`../learning/README.md`](../learning/README.md#evidence-labels-authoritative-definition):

| Nhãn trong lộ trình tiếng Việt | Ý nghĩa | Nhãn tương ứng trong dossier tiếng Anh |
| --- | --- | --- |
| **Source-verified** | Đọc trực tiếp source/configuration tại đường dẫn được ghi. | Observed |
| **Test-asserted** | Có test trong repository khẳng định hành vi; test có thể chưa được chạy trong phiên hiện tại. | Test-asserted |
| **Runtime-verified** | Đã thực sự chạy test/harness/hệ thống và quan sát kết quả; ghi rõ ngày, commit/scope. | Test-confirmed / Runtime-confirmed |
| **Decision-recorded** | Được ghi nhận trong A4 baseline/decision register hoặc quyết định kiến trúc được chấp nhận; **không** tự động biến đề xuất thành implementation. | A4 status / Decision status |
| **Proposed** | Thiết kế/định hướng tương lai, chưa được implement. | Proposed |
| **Assumption / Unknown** | Chưa đủ bằng chứng; cần đo đạc hoặc quyết định thêm. | Inference / Unverified |

**Nguyên tắc bất biến:**

- Không tuyên bố test đã chạy lại nếu chưa chạy. Số liệu lịch sử phải ghi rõ ngày/commit/scope.
- Một test pass không chứng minh production readiness. Sự hiện diện của code không chứng minh guarantee đã đạt được.
- Tài liệu `Verified` chỉ có nghĩa đã rà soát theo phạm vi bằng chứng đã nêu, không phải người học đã master hay hệ thống đã sẵn sàng production.
- Trạng thái quyết định A4 chỉ lấy từ [`A4-3B-3.2...`](../A4-3B-3.2-V1-Baseline-and-Authorization-Principle-Contract.md) và [`A4-3B-3.3...`](../A4-3B-3.3-Decision-Register.md). Không tự ý thăng cấp Pending/Proposed/Deferred thành đã triển khai.

## 4. Hiện trạng nShop trong một trang

**Đang triển khai (Source-verified):**

- **Catalog** — bounded context dùng Event Sourcing + CQRS: gRPC → MediatR → aggregate `Product`/`Category` → EventStoreDB stream; relay trong Catalog API phát domain events sang Kafka; `Catalog.SyncService` tiêu thụ và đồng bộ MongoDB, Elasticsearch, Redis; API đọc MongoDB/Elasticsearch.
- **Inventory** — bounded context dùng Clean Architecture + PostgreSQL/EF Core: gRPC → xác thực JWT và authorization behavior → MediatR handler → transaction với advisory lock/`FOR UPDATE`, idempotency record và transactional outbox → Kafka. Service có background outbox publisher.
- **Nền tảng** — .NET 8, gRPC/Protobuf, Kafka, EventStoreDB, PostgreSQL, MongoDB, Elasticsearch, Redis, Aspire local orchestration, OpenTelemetry defaults, xUnit/Testcontainers.

**Chưa triển khai hoặc chỉ là định hướng (không phải kiến trúc hiện tại):**

- Tenant registration/self-service, custom domain, storefront, template store, payment methods, orders, customers: **chưa có service/domain tương ứng trong repo**.
- `Tenancy.Abstractions` có một số model/resolver nhưng hầu như chưa được nối vào luồng nghiệp vụ.
- Catalog chưa có authentication/tenant enforcement; Inventory production authorization bị chặn bởi các quyết định A4 (AD-07/AD-11/AD-14/AD-15).
- Chưa có CI/CD, Dockerfile, production deployment topology hoặc Kafka consumer trong repo cho `catalog`/`inventory.events`.
- Kiến trúc đích hướng tới microservices là **định hướng dài hạn**, không được vẽ như đã tồn tại. Xem [`architecture-learning-map.md`](./architecture-learning-map.md).

## 5. Bản đồ tài liệu

| Tài liệu | Mục đích |
| --- | --- |
| [`../README.md`](../README.md) | Cổng vào toàn bộ Knowledge Base, ground rules và liên kết A4. |
| [`architecture-learning-map.md`](./architecture-learning-map.md) | Bản đồ kiến trúc, service/module, data ownership, workflow end-to-end, hiện tại vs tương lai. |
| [`learning-roadmap.md`](./learning-roadmap.md) | Lộ trình học, phân loại L1–L4, prerequisite graph, thứ tự học, rubric tổng quát. |
| [`modules/`](./modules/) | 12 module học chính, mỗi module có giải thích, diagram, bài tập 4 mức và rubric. |
| [`progress-and-mastery.md`](./progress-and-mastery.md) | Theo dõi tiến độ học, bằng chứng bài tập và mức mastery; phân biệt hoàn thành tài liệu với năng lực. |
| [`ai-tutor-guide.md`](./ai-tutor-guide.md) | Hướng dẫn cho AI tutor: Socratic, dẫn nguồn, không bịa, không tuyên bố mastery thay người học. |
| [`maintenance-and-validation.md`](./maintenance-and-validation.md) | Quy trình cập nhật KB, kiểm tra link/citation, validate Mermaid, quản lý bằng chứng lịch sử. |
| [`../ai/README.md`](../ai/README.md) | AI operational reference tiếng Anh: tra cứu nhanh vị trí code, contract, limitation. |
| [`../learning/README.md`](../learning/README.md) | English evidence dossiers chuyên sâu theo 12 chủ đề gốc; giữ lịch sử kiểm chứng. |
| [`../A4-3B-3.2...`](../A4-3B-3.2-V1-Baseline-and-Authorization-Principle-Contract.md) · [`../A4-3B-3.3...`](../A4-3B-3.3-Decision-Register.md) | Nguồn có thẩm quyền về authorization baseline và trạng thái quyết định A4. |

## 6. Cách học hiệu quả

Mỗi module nên được học theo vòng lặp:

1. **Predict** — trả lời câu hỏi và phác họa flow trước khi đọc chi tiết.
2. **Read & trace** — đọc giải thích, mở source paths/dossier để kiểm chứng, tự vẽ lại diagram.
3. **Explain** — giải thích lại bằng lời của mình, chỉ ra trade-off và failure mode.
4. **Practice** — làm bài tập mức Hiểu, Phân tích, Thiết kế, Chuyển giao.
5. **Evaluate** — tự chấm theo rubric; ghi khoảng trống và câu hỏi mở vào progress tracker.
6. **Transfer** — áp dụng vào một bài toán khác chưa có trong nShop.

**Không học theo thứ tự số file cũ của dossier tiếng Anh.** Thứ tự chuẩn là trong [`learning-roadmap.md`](./learning-roadmap.md); dossier tiếng Anh là nơi tra cứu sâu khi module tương ứng yêu cầu.
