# nShop Knowledge Base

> **Chủ đề:** Cổng vào Knowledge Base kỹ thuật nShop · **Cập nhật:** 2026-12-15 (Mission KB & Learning Roadmap; Batch 1 reconciliation preserved) · **Trạng thái:** Verified navigation/evidence semantics; từng module/dossier có phạm vi bằng chứng riêng; Phase 4 chưa bắt đầu.

## 1. Bắt đầu từ đâu?

| Nhu cầu | Tài liệu |
| --- | --- |
| **Học kiến trúc và lộ trình tiếng Việt (ưu tiên)** | [`vi/README.md`](./vi/README.md) — bắt đầu tại đây |
| Bản đồ kiến trúc, workflow, hiện tại vs tương lai | [`vi/architecture-learning-map.md`](./vi/architecture-learning-map.md) |
| Lộ trình 12 module, phân loại L1–L4, prerequisite graph | [`vi/learning-roadmap.md`](./vi/learning-roadmap.md) |
| Theo dõi tiến độ và mastery (không đánh đồng với đọc tài liệu) | [`vi/progress-and-mastery.md`](./vi/progress-and-mastery.md) |
| Hướng dẫn AI tutor | [`vi/ai-tutor-guide.md`](./vi/ai-tutor-guide.md) |
| Bảo trì và kiểm chứng KB (link/citation/Mermaid) | [`vi/maintenance-and-validation.md`](./vi/maintenance-and-validation.md) |
| Tra cứu AI operational reference tiếng Anh | [`ai/README.md`](./ai/README.md) |
| English evidence dossiers chuyên sâu theo 12 chủ đề gốc | [`learning/README.md`](./learning/README.md) |
| Trạng thái/validation lịch sử | [`PROGRESS.md`](./PROGRESS.md) · [`RECONNAISSANCE.md`](./RECONNAISSANCE.md) (historical snapshot) |
| Quyết định/authorization A4 có thẩm quyền | [`A4-3B-3.2...`](./A4-3B-3.2-V1-Baseline-and-Authorization-Principle-Contract.md) · [`A4-3B-3.3...`](./A4-3B-3.3-Decision-Register.md) |

**Ngôn ngữ:** tài liệu học chính nằm trong [`vi/`](./vi/README.md), viết ưu tiên tiếng Việt và giữ thuật ngữ kỹ thuật tiếng Anh chuẩn. Các dossier tiếng Anh trong `learning/` và `ai/` được giữ làm nguồn đối chiếu chuyên sâu/lịch sử; khi mâu thuẫn, source code/configuration và A4 decision record có thẩm quyền cao nhất trong phạm vi tương ứng.

## 2. Mục tiêu và triết lý học

Knowledge Base giúp người học hiểu nShop như một **hệ thống hoàn chỉnh**, nắm công nghệ/cơ chế theo 5 câu hỏi **What → Why → How → nShop application → Independent use**, rồi tiến từ **Hiểu → Phân tích → Thiết kế → Chuyển giao**.

- Học qua điều tra, thiết kế, thực hành và phản biện trên hệ thống thật.
- Overengineering có kiểm soát được phép khi có giá trị học tập, nhưng phải nêu lý do tồn tại, vấn đề giải quyết, trade-off, production need, alternative đơn giản hơn và điều kiện thay đổi/bỏ.
- Không học thuộc framework; mục tiêu cuối là **independent engineering judgment**.
- **Không đồng nhất** việc đọc/hoàn thành tài liệu với mastery hay production readiness. Mastery chỉ được đánh giá qua bài tập và bằng chứng theo rubric trong `vi/progress-and-mastery.md`.

## 3. Quy ước bằng chứng

Dùng mapping đầy đủ trong [`vi/README.md`](./vi/README.md) và bảng gốc trong [`learning/README.md`](./learning/README.md#evidence-labels-authoritative-definition):

- **Source-verified / Observed:** đọc trực tiếp source/configuration tại đường dẫn được ghi.
- **Test-asserted:** có test khẳng định hành vi (phân biệt test tồn tại với test đã chạy).
- **Runtime-verified / Test-confirmed / Runtime-confirmed:** đã thực sự chạy test/harness/hệ thống; ghi ngày/commit/scope.
- **Decision-recorded:** A4 baseline/decision register/quyết định kiến trúc được chấp nhận; không tự động là implementation.
- **Proposed:** định hướng/thiết kế tương lai chưa implement.
- **Assumption / Unknown / Inference / Unverified:** chưa đủ bằng chứng hoặc suy luận; phải nói rõ.

**Quy tắc bất biến:**

- Không tuyên bố test đã chạy lại nếu chưa chạy; giữ tách biệt bằng chứng lịch sử 2026-12-14 và hồ sơ A4 2026-12-15 (commit `503bd05`, historical `aeb0c340`).
- Không biến Proposed/Pending/Deferred thành implemented; trạng thái A4 chỉ lấy từ A4 baseline/decision register.
- Không bịa implementation detail, số đo performance, guarantee hoặc production readiness.
- Một test pass không chứng minh production readiness; sự hiện diện của code không chứng minh guarantee đã đạt được.

## 4. Cấu trúc thư mục

```text
docs/knowledge-base/
├── README.md                      # cổng vào này
├── vi/                            # KB học chính tiếng Việt (ưu tiên)
│   ├── README.md
│   ├── architecture-learning-map.md
│   ├── learning-roadmap.md
│   ├── modules/01..12-*.md
│   ├── progress-and-mastery.md
│   ├── ai-tutor-guide.md
│   └── maintenance-and-validation.md
├── ai/                            # AI operational reference tiếng Anh
├── learning/                      # English evidence dossiers (12 chủ đề gốc)
├── A4-3B-3.2... / A4-3B-3.3...    # authorization baseline & decision register (authoritative)
├── PROGRESS.md / RECONNAISSANCE.md# lịch sử/validation/backlog (không ghi đè lịch sử)
└── tools/
    ├── validate-kb.js             # link/anchor/citation validator
    ├── validate-diagrams.mjs      # Mermaid render validation
    └── verification/              # runtime harnesses
```

## 5. Trạng thái hiện tại trong một dòng

nShop hiện có **hai bounded context độc lập**: Catalog (event sourcing/CQRS + EventStoreDB + relay Kafka + projection Mongo/ES/Redis) và Inventory (Clean Architecture + PostgreSQL/EF + khóa bi quan/idempotency + transactional outbox + Kafka). Các năng lực SaaS đầy đủ (tenant onboarding, custom domain, storefront/template, orders, customers, payments) **chưa được triển khai**; microservices hoàn chỉnh là **định hướng Proposed**, không phải hiện trạng. Xem [`vi/architecture-learning-map.md`](./vi/architecture-learning-map.md).
