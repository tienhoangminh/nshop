# Progress and Mastery Tracker

> **Chủ đề:** Theo dõi tiến độ học, bằng chứng bài tập và mastery · **Cập nhật:** 2026-12-15
>
> **Liên kết:** [Bắt đầu tại đây](./README.md) · [Learning roadmap](./learning-roadmap.md) · [AI tutor guide](./ai-tutor-guide.md)

## 1. Phân biệt ba thứ

| Khái niệm | Ý nghĩa | Cách ghi |
| --- | --- | --- |
| **Documentation read** | Đã đọc/đã xem tài liệu | Ghi `Read` và ngày; không phải mastery |
| **Exercise completed** | Đã làm bài tập, có sản phẩm cụ thể | Ghi mã bài, ngày, file/ghi chú, tự đánh giá |
| **Mastery demonstrated** | Có bằng chứng đạt mức Hiểu/Phân tích/Thiết kế/Chuyển giao theo rubric | Cần sản phẩm + tự đánh giá/tutor đánh giá; ghi rõ điểm yếu còn lại |

**Quy tắc:** không đánh dấu mastery chỉ vì đã đọc xong module hoặc vì tài liệu ghi `Verified`. Không sửa các trạng thái A4 hoặc limitation lịch sử khi ghi progress.

## 2. Bảng theo dõi module

Điền trạng thái của bạn; ban đầu tất cả là `Not Started` đối với người học mới (tài liệu đã tồn tại không có nghĩa người học đã học).

| Module | Mức | Đã đọc (ngày) | bài Hiểu | bài Phân tích | bài Thiết kế | bài Chuyển giao | Mastery hiện tại | Bằng chứng / ghi chú |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| M01 Hệ thống & kiến trúc | L1 | — | ☐ | ☐ | ☐ | ☐ | 0–4 | — |
| M02 Event Sourcing/EventStoreDB | L1 | — | ☐ | ☐ | ☐ | ☐ | 0–4 | — |
| M03 Kafka & async | L1 | — | ☐ | ☐ | ☐ | ☐ | 0–4 | — |
| M04 Projection/read consistency | L1 | — | ☐ | ☐ | ☐ | ☐ | 0–4 | — |
| M05 Giao dịch/đồng thời/idempotent API | L1 | — | ☐ | ☐ | ☐ | ☐ | 0–4 | — |
| M06 Transactional Outbox | L1 | — | ☐ | ☐ | ☐ | ☐ | 0–4 | — |
| M07 gRPC & contract | L1 | — | ☐ | ☐ | ☐ | ☐ | 0–4 | — |
| M08 Multi-tenancy/bảo mật/ủy quyền | L1 | — | ☐ | ☐ | ☐ | ☐ | 0–4 | — |
| M09 Data stores/read model/search/cache | L1 | — | ☐ | ☐ | ☐ | ☐ | 0–4 | — |
| M10 Observability/vận hành/phục hồi | L2 | — | ☐ | ☐ | ☐ | ☐ | 0–4 | — |
| M11 Testing/xác minh bằng chứng | L2 | — | ☐ | ☐ | ☐ | ☐ | 0–4 | — |
| M12 System design/trade-offs/tiến hóa | L1 | — | ☐ | ☐ | ☐ | ☐ | 0–4 | — |

## 3. Thang mastery cá nhân

| Mức | Điều kiện tối thiểu | Bằng chứng nên lưu |
| --- | --- | --- |
| 0 — Not yet | Chưa giải thích đúng khái niệm/flow | Ghi chú lỗi/câu hỏi cần học lại |
| 1 — Hiểu | Giải thích đúng bằng lời của mình, không copy; trả lời đúng câu Level 1 | Ghi chú/bản tóm tắt ngắn, sơ đồ tự vẽ |
| 2 — Phân tích | Trace đúng source/flow; dự đoán duplicate/failure/concurrency; chỉ đúng limitation | Sơ đồ flow + bảng failure + trích dẫn source |
| 3 — Thiết kế | Đề xuất giải pháp độc lập; so sánh >=2 phương án; trade-off; failure/security/observability | Bài thiết kế + rubric >=70 điểm, không điểm liệt |
| 4 — Chuyển giao | Áp dụng sang bài toán mới; nhận diện khi nào không dùng nShop approach; bảo vệ trước phản biện | Bài chuyển giao + phản biện/trả lời + ghi chú giới hạn |

**Điểm liệt:** với mỗi bài Thiết kế/Chuyển giao, nếu phần Correctness hoặc Security dưới 50% hoặc có tuyên bố không có bằng chứng/không trung thực về test → không đạt mastery dù tổng điểm cao.

## 4. Nhật ký bài tập

Mỗi lần làm bài, thêm một dòng vào file/ghi chú cá nhân (không cần ghi đáp án vào repo):

| Ngày | Module | Mức | Bài | Sản phẩm (đường dẫn/ghi chú) | Điểm tự đánh giá | Điểm tutor/đánh giá | Điểm yếu/cần học lại |
| --- | --- | --- | --- | --- | --- | --- | --- |
| — | — | — | — | — | — | — | — |

## 5. Kế hoạch học tuần mẫu

| Buổi | Nội dung | Đầu ra bắt buộc |
| --- | --- | --- |
| 1 | M01 + vẽ lại architecture map từ trí nhớ | Sơ đồ + giải thích 5 phút; bài M01 L1/L2 |
| 2 | M02 + trace Create/Update Product | Sequence diagram tự vẽ + trả lời conflict/event evolution |
| 3 | M03 + trace relay/consumer/DLQ | Bảng producer/key/ordering + failure M03 L2 |
| 4 | M04 + phân tích KL-11/13/14 | Flow projection + thiết kế idempotency/revision |
| 5 | M05 + lock hierarchy/idempotency | Trace Reserve/Receive/Transfer + thiết kế mới |
| 6 | M06 + outbox lease/fencing | Timeline duplicate + thiết kế outbox/CDC |
| 7 | M07 + gRPC contract/auth/error | Trace request + thiết kế contract Orders |
| 8 | M08 + A4 status/tenant layers | Bảng 9 permissions + thiết kế migration Catalog tenancy |
| 9 | M09 + data ownership/schema | ER/index/retention + thiết kế read model |
| 10 | M10 + failure playbook | Dashboard/SLO + trace async design |
| 11 | M11 + test gap analysis | Test plan Orders/projection + evidence review |
| 12 | M12 capstone | Thiết kế Orders + roadmap 10K/100K/1M + tự chấm rubric |

## 6. Quy trình tự đánh giá

1. **Trước khi học:** viết 3 điều bạn đã biết và 3 câu hỏi chưa biết.
2. **Sau khi đọc:** trả lời câu hỏi từ trí nhớ, mở tài liệu kiểm tra, sửa lỗi.
3. **Sau khi làm bài:** chấm theo rubric; ghi rõ điểm yếu, không che giấu phần chưa kiểm chứng.
4. **Sau 1 tuần:** làm lại một bài Level 2/3 không xem tài liệu để kiểm tra retention/chuyển giao.
5. **Khi dùng AI tutor:** yêu cầu tutor đặt câu hỏi phản biện, không đưa đáp án ngay; ghi lại nhận xét của tutor vào log.

## 7. Liên hệ với bằng chứng kỹ thuật

- Nếu bạn tìm thấy tài liệu/source không khớp: ghi vào mục “Câu hỏi mở” bên dưới và cập nhật KB theo [`maintenance-and-validation.md`](./maintenance-and-validation.md), không tự sửa A4 decision status hay application source.
- Số liệu test lịch sử/A4 trong KB **không phải** kết quả mission hiện tại; muốn dùng cho báo cáo production, phải chạy lại với ngày/commit/scope ghi rõ.

## 8. Câu hỏi mở cá nhân

- [ ] Điều gì tôi vẫn chưa thể giải thích mà không nhìn tài liệu?
- [ ] Giả định nào trong bài thiết kế của tôi chưa có bằng chứng?
- [ ] Tôi đã thử phản biện chính giải pháp của mình chưa?
- [ ] Tôi có đang nhầm “đọc xong” với “làm được” không?
