# Module 04 — Projection, idempotency và nhất quán read model

> **Mức:** L1 — Core · **Trạng thái:** Source-verified; một số hành vi có runtime harness 2026-12-14 · **Cập nhật:** 2026-12-15
>
> **Mandatory prerequisites:** [M02 — Event Sourcing](./02-event-sourcing-cqrs-eventstoredb.md), [M03 — Kafka](./03-kafka-va-giao-tiep-bat-dong-bo.md)
>
> **Recommended background:** MongoDB/Elasticsearch/Redis ở mức sử dụng; đọc event replay ở M02
>
> **Liên kết:** [Dossier tiếng Anh: Topic 01](../../learning/01-projection-idempotency-ordering-consistency.md) · [AI catalog-projection](../../ai/services/catalog-projection.md) · [AI data-stores](../../ai/data-stores.md)

## 1. Mục tiêu học tập

1. Giải thích projection là gì và vì sao read model là **derived state**.
2. Phân biệt các loại idempotency: set, union, relative, insert/root creation.
3. Giải thích revision/checkpoint/ordering và vì sao at-least-once buộc projection phải idempotent.
4. Trace SyncService từ Kafka message đến MongoDB/Elasticsearch/Redis, kể cả failure/retry/DLQ.
5. Nhận diện defect và gap trong nShop: KL-11, KL-13, KL-14, KL-15, KL-32, KL-33, KL-34, KL-36, KL-40.

## 2. Projection và read model

**Projection** là quá trình biến event đã xảy ra thành state phục vụ đọc. Trong nShop, Catalog read model gồm:

- **MongoDB** (`Catalog.ProductDto`, `Catalog.CategoryDto`) — nguồn cho `FindProductById`/`FindCategoryById`.
- **Elasticsearch** (`productindexdocument`) — nguồn cho `FulltextSearch`.
- **Redis** — cache write-through, hiện **không có reader** (KL-10/Latent KL-34).

Projection chạy **bất đồng bộ** sau khi event đã được append vào EventStoreDB và relay phát qua Kafka. Vì vậy read model là **eventually consistent**: command thành công chưa có nghĩa query đọc được ngay.

```mermaid
sequenceDiagram
  autonumber
  participant ES as EventStoreDB
  participant R as Projection relay
  participant K as Kafka catalog-projection
  participant W as KafkaPullServiceWorker
  participant H as 3 handlers
  participant M as MongoDB
  participant E as Elasticsearch
  participant D as Redis

  ES-->>R: event (domain JSON)
  R->>K: produce key=streamId + headers
  K-->>W: consume message
  W->>W: validate headers + resolve event type + deserialize
  par Concurrent fan-out
    W->>H: Cache handler
    H->>D: set/remove cache
  and
    W->>H: Elasticsearch handler
    H->>E: index/delete
  and
    W->>H: Mongo handler
    H->>M: insert/update/addToSet
  end
  alt tất cả thành công
    W->>K: commit offset
  else lỗi
    W->>W: classify + retry hoặc DLQ
  end
```

## 3. Idempotency dưới at-least-once

Vì message có thể được gửi lại (retry/ack loss/rebalance/replay), projection handler phải cho kết quả cuối cùng ổn định dù chạy lặp. Bốn nhóm kỹ thuật:

| Nhóm | Ý tưởng | Ví dụ trong nShop | Lưu ý |
| --- | --- | --- | --- |
| **Insert / root creation** | Chỉ tạo root document một lần; nếu đã tồn tại thì xử lý duplicate/stale | MongoDB: `InsertOne`, bắt `DuplicateKey`, phân loại bằng `ProjectionRootCreationClassifier` | Chỉ bảo vệ creation; update/variant chưa có guard đầy đủ (KL-13) |
| **Set** | Gán/ghi đè giá trị theo khóa/id | `$set` cho publish/unpublish/update fields; Elasticsearch index/put | Idempotent theo giá trị cuối, nhưng có thể ghi đè state mới bằng event cũ nếu không có revision guard |
| **Union / add-to-set** | Thêm phần tử vào tập, chạy lại không nhân đôi | `$addToSet` cho variants/dimensions | Nếu MongoDB trả `ModifiedCount=0` khi no-op, handler hiện ném `SyncHandlerException` → retry/DLQ (KL-15) |
| **Relative / increment** | Cộng dồn tương đối | Không phải điểm mạnh của Catalog projection | Cần lưu event ID/dedup record để tránh cộng trùng; nShop chưa có inbox/dedup table |

**Revision guard và checkpoint:**

- `ProjectionRevision`/`LastEventId` tồn tại trong DTO nhưng thực tế chỉ được dùng ở root creation; Mongo update filter theo `Id` không theo revision, Elasticsearch/Redis ghi vô điều kiện (KL-13).
- `ProjectionRevisionClassifier` có state machine `InitialCreation`, `Next`, `Stale`, `MissingGap` nhưng production chỉ dùng cho creation validation.
- Checkpoint/offset commit nằm ở Kafka consumer (`EnableAutoCommit=false`); commit source offset sau khi handlers thành công hoặc DLQ ghi xong. Không có atomic check point chung với 3 store.

## 4. Các lỗi/giới hạn thực tế cần hiểu (không chỉ học lý thuyết)

| ID | Hành vi | Hệ quả |
| --- | --- | --- |
| **KL-11** | `MongoDbReadModelSyncEventHandler` kiểm tra `is ProductCreatedEvent` trước switch; `ProductUpdatedEvent` kế thừa `ProductCreatedEvent` nên bị route vào root creation → `ValidateCreationMetadata` ném `InvalidDataException` → Permanent → DLQ | Update sản phẩm **không bao giờ** vào MongoDB; Elasticsearch/Redis vẫn cập nhật → 3 store diverge |
| **KL-13** | Update/variant/dimension không có revision guard; Elasticsearch/Redis ghi vô điều kiện | Event cũ/redelivered có thể ghi đè state mới nếu ordering bị lệch |
| **KL-14** | 3 handler chạy đồng thời qua `Task.WhenAll`; một store commit trước store khác lỗi | Partial write; retry/DLQ để lại divergence |
| **KL-15** | Variant/dimension Mongo handler ném `SyncHandlerException` khi `ModifiedCount==0` | Redelivery/no-op bị coi là lỗi unclassified rồi DLQ |
| **KL-32** | `Task.WhenAll` chỉ ném exception đầu tiên theo registration order (Cache → ES → Mongo) | Lỗi transient từ Redis/ES có thể che Permanent error của Mongo; classifier báo sai loại lỗi |
| **KL-33** | Retryable/Unclassified dùng chung budget nhỏ (default 3); outage dài hơn budget → DLQ message hợp lệ, commit offset | Read model gap không tự phục hồi; không có DLQ consumer/replay tool |
| **KL-34** | Redis write-through lưu `ProductDto` mapped từ create/update event đơn lẻ, state Draft, không variants, revision -1 | Latent vì chưa có reader; nếu dùng cache sẽ đọc dữ liệu lossy |
| **KL-36** | Missing root document: `$set` handler no-op im lặng; `$addToSet`/positional throw | Sau khi create bị DLQ, event sau mất hoặc sinh DLQ noise |
| **KL-40** | Worker gọi `Consume()` blocking trước `await` đầu tiên | Host startup bị treo trên topic idle; `ApplicationStarted` không raise |

## 5. Design decisions và trade-offs

- **Fan-out đồng thời vs tuần tự:** đồng thời giảm latency nhưng tạo partial failure và khó xác định lỗi ưu tiên; tuần tự dễ lý luận nhưng head-of-line blocking. nShop chọn fan-out và hiện có các lỗi KL-14/KL-32.
- **Projection idempotency:** root creation duplicate-key classification hợp lý cho tạo mới; nhưng muốn đúng cho update need revision guard/event id dedup/inbox. Đây là ví dụ tốt về “có code không có nghĩa guarantee thực sự được thực hiện”.
- **Read model ở nhiều store:** Mongo cho document query, ES cho search, Redis cho cache; lợi ích đọc chuyên biệt nhưng tăng consistency cost và vận hành. Khi nào nên bỏ Redis/ES nếu chưa dùng? (Redis hiện không có reader.)
- **Không có DLQ replay tool:** vận hành phải hiểu rủi ro mất read model sau outage; production cần replay/rebuild tooling và idempotent projection.

### Cách kiểm soát duplicate/replay trong tương lai

- Gắn `EventId`/`ProjectionRevision` vào document, dùng conditional update theo `(id, revision)` hoặc inbox collection để dedup.
- Tách projection theo sink hoặc transaction/outbox cho từng store; xử lý lỗi permanent kiểm tra trước khi retry; ghi DLQ có replay.
- Khi rebuild read model: dùng replay có kiểm soát, giới hạn/backpressure, hoặc tạo version read model mới rồi chuyển traffic.

## 6. Bài tập và rubric

### Level 1 — Hiểu

1. Projection khác command handler ở đâu? Vì sao read model có thể cũ sau khi command thành công?
2. Cho ví dụ set, union, insert idempotency; giải thích vì sao `ModifiedCount=0` có thể là no-op hợp lệ nhưng nShop lại coi là lỗi ở một số handler.

### Level 2 — Phân tích

1. Trace một `ProductUpdatedEvent`: đi qua relay nào, vào consumer nào, rơi vào handler nào, lỗi gì, DLQ hay không? Chỉ ra store nào cập nhật/cập nhật thế nào.
2. Nếu Mongo bị lỗi tạm thời trong khi Redis/ES thành công, hãy mô tả trạng thái cuối và cách hệ thống retry. Liệt kê ít nhất 3 hậu quả và 2 cách phát hiện.
3. Giải thích KL-40: vì sao `Consume()` blocking ảnh hưởng lifecycle host? Nêu cách sửa code/test.

### Level 3 — Thiết kế

1. Thiết kế lại MongoDB projection để chịu duplicate/out-of-order và báo cáo rõ revision/event id. So sánh 2 phương án: conditional update với revision; inbox/dedup collection. Nêu schema, query, failure mode và migration.
2. Thiết kế DLQ replay tooling: yêu cầu input, idempotency, ordering, audit, tenancy và test acceptance. Nêu cách tránh replay tạo DLQ lần nữa.

### Level 4 — Chuyển giao

1. Một hệ thống khác có 2 read model (SQL reporting + search engine) cập nhật từ event stream. Hãy thiết kế projection idempotent, observability và quy trình rebuild mà không dùng MongoDB duplicate-key trick. So sánh với nShop và chỉ ra khi nào nên chỉ dùng một read model.

### Rubric

Dùng rubric chung [Learning roadmap §5](../learning-roadmap.md). Điểm tối thiểu: Level 1 phân biệt đúng projection/idempotency; Level 2 chỉ ra đúng ít nhất 3 KL và trace flow; Level 3 có 2 phương án, schema/recovery/migration; Level 4 áp dụng được sang read model khác.

## 7. Tự kiểm tra nhanh

- [ ] Tôi tự vẽ lại flow SyncService và nêu thứ tự commit offset/DLQ.
- [ ] Tôi giải thích được KL-11 bằng cơ chế kế thừa event và dispatch.
- [ ] Tôi biết vì sao revision guard hiện chỉ bảo vệ root creation.
- [ ] Tôi có thể thiết kế projection mới chịu duplicate/out-of-order.
- [ ] Tôi đã ghi kết quả bài tập vào [`progress-and-mastery.md`](../progress-and-mastery.md).
