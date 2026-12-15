# Maintenance and Validation — Bảo trì và kiểm chứng Knowledge Base

> **Chủ đề:** Quy trình cập nhật KB, kiểm tra link/citation, validate Mermaid và quản lý bằng chứng · **Cập nhật:** 2026-12-15
>
> **Liên kết:** [Bắt đầu tại đây](./README.md) · [Learning roadmap](./learning-roadmap.md) · [AI change-impact-guide](../ai/change-impact-guide.md) · [AI build-test-run](../ai/build-test-run.md) · [A4 decision register](../A4-3B-3.3-Decision-Register.md)

## 1. Nguồn sự thật và thẩm quyền

| Loại thông tin | Nguồn có thẩm quyền | Quy tắc |
| --- | --- | --- |
| Hành vi application/config | Source code, `.proto`, `.csproj`, `appsettings.json`, migration | Kiểm tra source trước khi khẳng định; ghi `Source-verified`; không suy diễn quá mức |
| Trạng thái quyết định A4 | [`A4-3B-3.2...`](../A4-3B-3.2-V1-Baseline-and-Authorization-Principle-Contract.md), [`A4-3B-3.3...`](../A4-3B-3.3-Decision-Register.md) | Chỉ đọc/trích dẫn; **không** thay đổi status, không thăng cấp Pending/Proposed/Deferred |
| Limitation/risk/dead code | [`../ai/known-limitations.md`](../ai/known-limitations.md) | Dùng `KL-xx`; thêm limitation mới phải theo quy trình registry, không tự đổi ID cũ |
| Lộ trình học/navigation | [`README.md`](./README.md), [`architecture-learning-map.md`](./architecture-learning-map.md), [`learning-roadmap.md`](./learning-roadmap.md) | Giữ prerequisite graph/dependency đồng bộ với module; không tạo module không có mục đích |
| Evidence label semantics | [`README.md`](./README.md) và [`../learning/README.md`](../learning/README.md#evidence-labels-authoritative-definition) | Ghi rõ Source-verified/Test-asserted/Runtime-verified/Decision-recorded/Proposed/Unknown; phân biệt historical/current |
| Test/build commands | [`../ai/build-test-run.md`](../ai/build-test-run.md) | Chỉ báo test đã chạy khi thực sự chạy; nêu ngày/commit/scope; không dùng số liệu lịch sử như kết quả mới |

**Không được:** sửa application source, A4 baseline/register, migration, config application hoặc commit/stage/push trong quá trình bảo trì tài liệu nếu chưa có yêu cầu riêng.

## 2. Khi nào cần cập nhật KB?

Kiểm tra thay đổi theo [`../ai/change-impact-guide.md`](../ai/change-impact-guide.md). Các trigger chính:

- Thay đổi domain event/contract/proto/DB schema/migration → cập nhật module 02, 04, 07, 09 và dossier tiếng Anh liên quan; kiểm tra diagram/data ownership.
- Thay đổi transaction/lock/idempotency/outbox/publisher → cập nhật M05/M06, KL registry, diagram failure/recovery.
- Thay đổi Kafka/relay/consumer/DLQ/retry/partition → cập nhật M03/M04/M10, `../ai/messaging-map.md`.
- Thay đổi auth/tenancy/authorization/A4 decision → cập nhật M07/M08 và trích dẫn A4 đúng trạng thái; không tự diễn giải là đã approved.
- Thay đổi config/AppHost/observability/health → cập nhật M01/M09/M10, `../ai/configuration-map.md`.
- Thay đổi cấu trúc module/bài tập → cập nhật `learning-roadmap.md` graph, README module list, progress template, cross-reference.
- Phát hiện limitation/defect mới → thêm/cập nhật `ai/known-limitations.md` (nếu trong scope) và nêu rõ mức độ/basis; không xóa lịch sử.

## 3. Quy trình cập nhật một thay đổi

1. **Xác định phạm vi:** chỉ file tài liệu liên quan; giữ diff nhỏ, dễ review.
2. **Đọc source/A4/dossier hiện có:** xác nhận claim và bằng chứng; đánh dấu điều chưa chắc là Unknown thay vì đoán.
3. **Sửa nội dung:** dùng tiếng Việt cho tài liệu học chính; giữ thuật ngữ kỹ thuật; cập nhật `Cập nhật/Last verified` và ngày nếu cần.
4. **Cập nhật diagram:** sửa source Mermaid; kiểm tra diagram theo implementation/concept; phân biệt current vs Proposed; chạy validate Mermaid thực tế.
5. **Cập nhật navigation/cross-reference:** link từ module tới dossier/source/AI reference; không duplicate nội dung dài.
6. **Cập nhật progress/maintenance:** nếu thêm/bớt module/bài tập/quy trình; ghi limitation/known gap vào đúng nơi.
7. **Kiểm tra tự động:** chạy validator link/citation và Mermaid script; sửa lỗi trong phạm vi đã sửa.
8. **Tự review:** đọc lại diff, đối chiếu source, kiểm tra `git diff --check`, không sửa file ngoài scope/pre-existing unrelated.
9. **Báo cáo:** liệt kê thay đổi, evidence, kết quả kiểm chứng và giới hạn còn lại; không tuyên bố đã chạy test nếu chưa chạy.

## 4. Kiểm tra link, anchor và citation

Công cụ hiện có:

```bash
node docs/knowledge-base/tools/validate-kb.js
```

**Validator làm gì:**

- Kiểm tra link nội bộ tồn tại và anchor `#...` trong file Markdown đích.
- Phát hiện code fence lẻ; resolve citation `path:line`/`path:start-end` theo tên file/đường dẫn; kiểm tra dòng tồn tại/trong range.
- Cảnh báo citation bắt đầu trên dòng trống hoặc brace `}` (thường do line shift) và đếm tổng citation.

**Validator không kiểm chứng:**

- Citation có thực sự chứng minh claim hay không (semantic accuracy).
- Số liệu test/count/ngày/commit có đúng không.
- Diagram có render được hay không (chỉ kiểm tra fence, không parse Mermaid).
- Status/evidence/A4 correctness; tính đúng của prerequisite graph; learning effectiveness.

**Lưu ý pre-existing:** repo hiện có `docs/knowledge-base/audits/Master-Remediation-Backlog.md` là artifact audit chưa tracked, chứa các citation shorthand ambiguous. Validator quét toàn bộ `docs/knowledge-base/**/*.md` (kể cả file chưa tracked) nên có thể báo lỗi trong file này dù không thuộc phạm vi tài liệu học. Không tự ý sửa/xóa artifact audit khi chưa được phép; khi báo cáo, ghi rõ lỗi nằm ngoài phạm vi thay đổi. Với file đã sửa trong mission, cần đảm bảo không phát sinh lỗi/cảnh báo mới và ưu tiên dọn cảnh báo cũ liên quan.

## 5. Validate Mermaid bằng parser/renderer thực tế

**Bắt buộc:** không tuyên bố diagram đã validate nếu chỉ đọc source text. Dùng Mermaid CLI (`mmdc`) hoặc parser/renderer Mermaid-compatible thực tế, render thành công, sau đó đối chiếu nội dung diagram với source/khái niệm.

Cài đặt tạm (không thêm dependency vào repo):

```bash
mkdir -p /tmp/nshop-mermaid-tools
npm install --prefix /tmp/nshop-mermaid-tools @mermaid-js/mermaid-cli@11.4.2
```

Chạy validate toàn bộ diagram trong Knowledge Base (mặc định bỏ qua thư mục `audits/` chưa tracked):

```bash
MMDC=/tmp/nshop-mermaid-tools/node_modules/.bin/mmdc \
PUPPETEER_EXECUTABLE_PATH='/Applications/Google Chrome.app/Contents/MacOS/Google Chrome' \
node docs/knowledge-base/tools/validate-diagrams.mjs
```

Nếu muốn kiểm tra cả audit backlog:

```bash
MMDC=... PUPPETEER_EXECUTABLE_PATH=... node docs/knowledge-base/tools/validate-diagrams.mjs --include-audits
```

**Script làm gì:**

- Tìm tất cả block ` ```mermaid ` trong Markdown thuộc `docs/knowledge-base` (trừ `audits/` mặc định).
- Ghi từng diagram ra thư mục tạm, chạy `mmdc` render SVG, kiểm tra exit code/file output; báo `PASS`/`FAIL` theo `file#blockIndex`.
- Không thay đổi file trong repo; xóa thư mục tạm sau khi xong.
- Không chứng minh tính đúng kỹ thuật/nội dung; đó là bước review thủ công đối chiếu source/decision/document.

**Quy trình sau khi render đạt:**

1. Đọc diagram đã render/đối chiếu text: component names/direction/sync-async/data ownership/current vs Proposed đúng không.
2. Đối chiếu sequence order với implementation (ví dụ auth trước transaction, commit trước publish, DLQ trước commit offset).
3. Kiểm tra readability: diagram quá lớn → split; nhãn rõ; không nhồi mọi thứ vào một hình.
4. Nếu sửa diagram, chạy lại script; ghi kết quả vào báo cáo cuối.

## 6. Quy ước diagram

- Default: Mermaid trong Markdown, source editable. Loại diagram phù hợp: `flowchart`, `sequenceDiagram`, `stateDiagram-v2`, `erDiagram`, `classDiagram`.
- Mỗi diagram có scope rõ; dùng tên component/thuật ngữ chính xác; phân biệt current vs Proposed (dashed/subgraph/label rõ).
- Sequence diagram: auth, transaction, publish, ack/commit/DLQ đúng thứ tự; không vẽ dependency không tồn tại.
- Architecture diagram: đối chiếu project references/config/source; không vẽ Orders/Payments/Storefront như hiện tại nếu chưa implement.
- Diagram phức tạp nên theo progression: conceptual → mechanism → nShop implementation → failure/alternative.
- Không dùng hình ảnh thủ công khi source-based Mermaid phù hợp; không tạo diagram chỉ để trang trí.

## 7. Bảo trì lộ trình và bài tập

- Khi thêm/đổi module: cập nhật bảng module, prerequisite graph (solid mandatory/dotted recommended), thứ tự chuẩn, cross-reference, README và progress template.
- Kiểm tra dependency: không cycle; mọi mandatory edge thỏa thứ tự; tách rõ mandatory vs recommended; mỗi module có lý do tồn tại và không lặp nội dung.
- Bài tập phải có 4 mức Hiểu → Phân tích → Thiết kế → Chuyển giao, tiêu chí/rubric rõ; không đưa đáp án ngay khi mục đích là luyện tập; không đồng nhất “đọc xong” với mastery.
- Không sửa `progress-and-mastery.md` thay người học để tuyên bố mastery; chỉ cung cấp template/quy trình.
- Giữ distinction documentation complete / exercise complete / mastery demonstrated trong mọi báo cáo.

## 8. Checklist trước khi kết thúc thay đổi

- [ ] Đã đối chiếu source/A4/known-limitations cho claim mới.
- [ ] Không sửa source, migration, A4 status hoặc unrelated user files.
- [ ] Link/anchor/citation hợp lệ; chạy `validate-kb.js` và ghi nhận kết quả (kể cả lỗi pre-existing ngoài scope).
- [ ] Tất cả Mermaid diagrams liên quan đã render thực tế bằng `validate-diagrams.mjs`; đã đối chiếu nội dung với implementation.
- [ ] `git diff --check` sạch; diff reviewable; không stage/commit.
- [ ] Cập nhật navigation/roadmap/progress/maintenance nếu cần.
- [ ] Báo cáo rõ điều đã xác minh, chưa xác minh (Unknown), test/build nào không chạy lại.
