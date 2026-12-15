# Module 03 — Kafka và giao tiếp bất đồng bộ

> **Mức:** L1 — Core · **Trạng thái:** Source-verified + external library semantics; runtime evidence chỉ ở phạm vi harness/ghi chú · **Cập nhật:** 2026-12-15
>
> **Mandatory prerequisites:** [M01 — Hệ thống nShop và kiến trúc](./01-he-thong-nshop-va-kien-truc.md)
>
> **Recommended background:** [M02 — Event Sourcing](./02-event-sourcing-cqrs-eventstoredb.md); kiến thức Kafka cơ bản (topic, partition, consumer group)
>
> **Liên kết:** [Architecture map](../architecture-learning-map.md) · [Dossier tiếng Anh: Topic 02](../../learning/02-reliable-event-relay.md) · [Topic 03](../../learning/03-kafka-consumers-retry-dlq.md) · [AI messaging-map](../../ai/messaging-map.md) · [AI catalog-relay](../../ai/services/catalog-relay.md) · [AI catalog-projection](../../ai/services/catalog-projection.md)

## 1. Mục tiêu học tập

1. Giải thích topic, partition, offset, consumer group, rebalance và ý nghĩa của chúng với nShop.
2. Phân biệt delivery semantics: at-most-once, at-least-once, effectively-once và giới hạn thực tế.
3. Trace Catalog relay → Kafka → SyncService; trace Inventory outbox → Kafka.
4. Đánh giá partition key/ordering và các lỗi ordering/duplicate trong nShop (KL-17, KL-19, KL-21, KL-24, KL-33, KL-38, KL-39, KL-40).
5. Thiết kế consumer idempotent, retry/DLQ và backpressure cho một capability mới.

## 2. Mental model: Kafka là log phân tán, không phải queue xóa-message

- **Topic** là một log message có tên; được chia thành các **partition**.
- Mỗi message trong partition có **offset** tăng dần; consumer đọc theo offset và tự quản lý **commit** offset đã xử lý.
- Một **consumer group** chia các partition giữa các consumer instance; một partition tại một thời điểm thuộc một consumer trong group.
- **Key** quyết định partition (theo partitioner); các message cùng key thường vào cùng partition, nhưng ordering end-to-end còn phụ thuộc retry/producer/consumer/outbox behavior.
- Message không bị xóa khi consumer đọc; retention cấu hình trên broker (repo chưa có cấu hình production).

**Trong nShop:** Kafka là broker trung tâm cho hai hướng độc lập: Catalog relay phát sự kiện; Inventory outbox phát integration event. SyncService là consumer duy nhất trong repo (tiêu thụ `catalog-projection`).

## 3. Các khái niệm theo góc nhìn nShop

### 3.1 Producer, partition key, ordering

| Producer | Topic | Key | Value/headers | Config ghi nhận |
| --- | --- | --- | --- | --- |
| Catalog integration relay | `catalog` (default) | EventStoreDB stream ID (aggregate GUID) | Integration event JSON; `x-event-id`, `event-type` | Aspire Kafka producer, `Acks.All`, `EnableIdempotence=true` |
| Catalog projection relay | `catalog-projection` | Stream ID | Raw domain event JSON; `x-event-id`, `x-stream-id`, `x-stream-revision`, `event-type` | Cùng producer cấu hình trên |
| Inventory outbox publisher | `inventory.events` (default key `Inventory:Kafka:Topic`) | Event type FullName | Integration event JSON; header không có gì đặc biệt | Bare `ProducerConfig`; theo librdkafka 2.15.0 default `acks=all`, idempotence off, timeout 300s |
| SyncService DLQ producer | `catalog-projection-dlq` | Original key | DLQ envelope JSON (web-cased) | Worker-owned producer, `acks=all`, idempotent |

**Hệ quả ordering:**

- Catalog: các event của cùng aggregate đi cùng key stream ID → cùng partition trong điều kiện bình thường; nhưng `Nack(Retry)` khi produce lỗi, server timeout retry (KL-39), hoặc callback concurrency trong client buffer có thể làm lệch thứ tự (KL-17); sau `MaxRetryCount` event bị **park**.
- Inventory: key là **event type name**, không phải aggregate/reservation ID → các event của cùng một reservation có thể vào partition khác nhau; consumer không có sequence number để tự sắp xếp lại (KL-21). Outbox retry backoff và multi-replica cũng cho phép overtaking.
- Catalog producer bật idempotence; Inventory producer không bật idempotence (librdkafka default tắt) → producer retry có thể duplicate (KL-21/KL-24).

### 3.2 Consumer group, offset, commit

```mermaid
flowchart LR
  subgraph Topic[Kafka topic catalog-projection]
    P0[Partition 0<br/>offset 0..N]
    P1[Partition 1<br/>offset 0..M]
    P2[Partition 2<br/>offset 0..K]
  end

  subgraph Group[Consumer group catalog-api-consumer]
    C1[SyncService instance 1]
    C2[SyncService instance 2]
  end

  P0 --> C1
  P1 --> C2
  P2 --> C1
  C1 -->|commit offset sau khi xử lý/DLQ xong| P0
  C1 -->|commit offset| P2
  C2 -->|commit offset| P1
```

- SyncService đặt `EnableAutoCommit=false`, `EnableAutoOffsetStore=false`, `AutoOffsetReset=Earliest`, subscribe một topic.
- Mỗi message: consume → retry inline theo budget → publish/commit offset. Nếu xử lý thành công, commit `offset+1`; nếu failure Permanent hoặc hết attempt, ghi DLQ **trước rồi mới commit** source offset.
- Consumer hiện là **single sequential loop**: một message lỗi/chậm chặn các partition còn lại; không có rebalance callback/backpressure (KL-19). Với consumer idle, `Consume()` blocking trước `await` đầu tiên làm `BackgroundService.StartAsync` không trả về (KL-40).

### 3.3 Delivery semantics

| Semantics | Ý nghĩa | Trong nShop |
| --- | --- | --- |
| At-most-once | Gửi/nhận tối đa một lần; có thể mất | Không phải guarantee chính |
| At-least-once | Có thể gửi/nhận lặp nhưng không mất nếu retry/ack đúng | Catalog relay và Inventory outbox là at-least-once; consumer có thể nhận duplicate |
| Exactly-once | Không trùng, không mất theo transaction end-to-end | Không có end-to-end EOS; chỉ có producer idempotence ở Catalog (không đủ cho cross-hop) hoặc root creation guard một phần ở Mongo |

**Kết luận:** consumer phải **idempotent** bằng khóa ổn định (`EventId`/`x-event-id`/`MessageId`), đặc biệt khi retry/duplicate/replay. Trong nShop chỉ root creation Mongo có guard idempotent một phần; update/variant/dimension chưa có revision guard đầy đủ (KL-13/KL-15).

### 3.4 Retry, DLQ, park, quarantine

```mermaid
sequenceDiagram
  autonumber
  participant P as Producer/relay/outbox
  participant K as Kafka
  participant C as SyncService consumer
  participant H as Projection handlers
  participant D as DLQ / park / quarantine

  P->>K: publish message
  K-->>C: consume (at-least-once)
  C->>H: chạy các handler (concurrent)
  alt tất cả thành công
    H-->>C: ok
    C->>K: commit offset
  else Permanent (InvalidData/Json)
    H-->>C: exception
    C->>D: ghi DLQ/park/quarantine
    D-->>C: xác nhận ghi
    C->>K: commit source offset
  else Retryable/Unclassified
    H-->>C: exception
    loop trong MaxProcessingAttempts (default 3)
      C->>H: retry với backoff
    end
    C->>D: hết budget → DLQ
    C->>K: commit source offset
  end
```

- **Catalog relay:** lỗi produce → `Nack(Retry)`; poison/không resolve type → park; `messageTimeout` 30s vs producer timeout 300s có thể park event hợp lệ sau ~5 phút outage (KL-39).
- **SyncService consumer:** `MaxProcessingAttempts` default 3, backoff 250ms–5000ms; failure classification dựa exception; `Retryable` và `Unclassified` dùng chung budget; outage dài có thể DLQ message hợp lệ (KL-33). Không có DLQ consumer/replay tool trong repo.
- **Inventory outbox:** claim 1 row/lần với `FOR UPDATE SKIP LOCKED`, lease 60s, backoff `min(300, 2^attempts)` giây, quarantine sau 10 attempt; lease ngắn hơn Kafka timeout 300s nên có thể duplicate với ≥2 replicas (KL-24); quarantine terminal (KL-38) và row không bị xóa (KL-37).

## 4. nShop application: hai pipeline thực tế

### 4.1 Catalog relay → Kafka

Catalog API chạy hai persistent-subscription worker trên `$all` (không filter server-side): `catalog-integration` phát integration event đã map (trừ danh sách exclusion) và `catalog-projection` phát raw domain event. Cả hai dùng classifier namespace `nShop.Catalog.DomainEvents.`; event type resolve null/không phải `ICatalogEvent`/JSON lỗi → park; ack chỉ sau Kafka xác nhận. Topic/group/start position đến từ cấu hình `Catalog:EventRelay`; AppHost mặc định `Start` nếu không cấu hình (replay từ đầu). Group đã tồn tại không được cập nhật settings, chỉ log drift.

### 4.2 SyncService consumer

SyncService nhận `catalog-projection`, parse headers `x-event-id`, `x-stream-id`, `x-stream-revision`, `event-type`, deserialize domain event, publish MediatR notification chạy 3 handler đồng thời (Cache → Elasticsearch → Mongo theo registration order). Chỉ commit offset sau khi tất cả handler thành công hoặc DLQ ghi thành công. Nếu một handler lỗi nhanh hơn handler khác, `Task.WhenAll` chỉ ném exception đầu tiên theo thứ tự đăng ký → có thể che Permanent error (KL-32), và một store đã commit trước store khác lỗi (KL-14).

### 4.3 Inventory outbox → Kafka

Outbox publisher chạy nền trong Inventory API, đọc bảng `outbox_messages` trong PostgreSQL. Mỗi batch claim một row due (`ORDER BY created_at`, `FOR UPDATE SKIP LOCKED`), set lease 1 phút; deserialize whitelist 4 integration event types; publish `inventory.events`; failure tăng attempt/backoff/quarantine; success set `published_at` có fencing theo lease. Hiện chưa có consumer cho `inventory.events` trong repo (KL-27).

## 5. Design decisions, trade-offs và production perspective

- **Key choice:** Catalog dùng aggregate/stream ID để giữ ordering theo aggregate; Inventory dùng event type → throughput theme nhưng mất per-entity ordering. Nếu cần order theo reservation/stock item, phải đổi key (và tính tới hot partition, số partition).
- **Acks/idempotence:** `acks=all` bảo đảm broker nhận đủ replica theo cấu hình; producer idempotence giảm duplicate do retry trong một session nhưng không thay thế consumer idempotency. Inventory bare config không bật idempotence; cần sửa nếu muốn giảm duplicate producer.
- **Backpressure:** SyncService xử lý tuần tự/retry inline → lag tăng khi downstream chậm; chưa có pause/rebalance/parallel partition processing. Với tải lớn cần thiết kế worker pool, max.poll, backoff/dead-letter queue, monitoring lag.
- **Retention & sizing:** repo không định nghĩa partition count/retention/replication cho production; đây là giả định cần đo cho 10K–100K–1M tenant (Module 12), không được bịa số.
- **Security:** Kafka hiện không có SASL/TLS trong config (development); production cần cơ chế xác thực/mã hóa, ACL theo topic, không đưa secret vào config commit.
- **Observability:** cần metrics lag/retry/DLQ/park/consumer time; hiện chỉ có log và outbox meter, thiếu async trace propagation (KL-46).

## 6. Failure scenarios

| Kịch bản | Kết quả hiện tại | Ý nghĩa / bài học |
| --- | --- | --- |
| Broker outage khi Catalog relay produce | Retry/Nack, server timeout 30s vs Kafka timeout 300s → park event hợp lệ sau ~5 phút (KL-39); event có thể vừa park vừa được produce sau đó | Cần align timeout, observability parked events, replay runbook |
| Duplicate delivery | Consumer có thể nhận lại cùng event; sync handlers chạy lại; Mongo root guard một phần, update không guard | Consumer idempotent bằng event ID + revision/state guard |
| Kafka down khi Inventory publish | Outbox retry backoff, sau 10 attempt quarantine; outage ~1 giờ có thể quarantine event hợp lệ | Phân biệt poison vs outage; cần requeue/operational runbook |
| SyncService xử lý message lỗi | Retry 3 lần rồi DLQ; không block các message khác trong partition? Thực tế single loop block toàn bộ partition xử lý | Head-of-line blocking; cần giới hạn retry/non-blocking hoặc DLQ sớm cho lỗi vĩnh viễn |
| Consumer idle lúc startup | `Consume()` blocking trước await đầu tiên → host start bị treo (KL-40) | Luôn tránh blocking call trong `BackgroundService`; move sang Task/await pattern |
| Rebalance/scale consumer | Không có callback/partition strategy tùy chỉnh; rebalance behavior chưa được test với broker thật | Cần test broker thật/measure khi scale |

## 7. Bài tập và rubric

### Level 1 — Hiểu

1. Phân biệt topic, partition, offset, consumer group bằng ví dụ `catalog-projection` và `inventory.events`.
2. Vì sao “Kafka bật idempotent producer” không có nghĩa consumer không cần idempotent?
3. Giải thích sự khác nhau giữa `Nack(Retry)` ở relay, retry trong consumer và quarantine ở outbox.

### Level 2 — Phân tích

1. Với một subscription reservation phát ra 3 event (`Reserved`, `Released` hoặc `Fulfilled`), giải thích vì sao Inventory hiện không đảm bảo đúng thứ tự event ở consumer. Nêu key hiện tại và đề xuất key thay thế kèm trade-off.
2. Trace một message bị `InvalidDataException` trong SyncService: nêu thứ tự retry/DLQ/commit offset và vì sao offset chỉ commit sau DLQ.
3. Tìm trong source/config hiện tại 3 chỗ có thể gây duplicate và 3 chỗ có thể mất event; phân loại theo at-least-once và recovery.

### Level 3 — Thiết kế

1. Thiết kế consumer mới cho `inventory.events` với yêu cầu: cập nhật read model availability, chịu duplicate, có DLQ, retry/backoff, observability, idempotency. Nêu event contract cần bổ sung (sequence/partition key?) và cách xử lý out-of-order.
2. Thiết kế cấu hình Kafka cho một topic có 3 partition, 2 consumer instance, peak 10x; nêu cách đo lag, rebalance plan, DLQ/retry policy và cơ chế tránh head-of-line blocking.

### Level 4 — Chuyển giao

1. Một hệ thống ghi log giao dịch cần đảm bảo không mất event nhưng có thể chịu duplicate; so sánh việc dùng Kafka trực tiếp + retry với transactional outbox/CDC. Khi nào bạn đề xuất chỉ dùng transactional database hoặc message broker không?
2. Thiết kế một pipeline event cho phép replay theo tenant/thời gian mà không làm sai dữ liệu đã đọc; nêu cấu trúc key, retention, compaction, offset reset và idempotent projection.

### Rubric

Dùng rubric chung [Learning roadmap §5](../learning-roadmap.md). Điểm tối thiểu: Level 1 định nghĩa đúng 5 thuật ngữ; Level 2 nêu đúng KL-17/19/21/24/33/39/40 và trace source; Level 3 có ít nhất 2 lựa chọn key/consumer/retry; Level 4 bảo vệ được phương án đơn giản hơn hoặc thiết kế chuyển giao.

## 8. Tự kiểm tra nhanh

- [ ] Tôi giải thích được vì sao Kafka là log, không phải queue thường.
- [ ] Tôi nêu được 3 producer trong nShop và key/config khác nhau của chúng.
- [ ] Tôi giải thích được một kịch bản duplicate và một kịch bản mất/treo event.
- [ ] Tôi biết consumer/DLQ/outbox hiện thiếu gì so với production.
- [ ] Tôi đã làm một bài thiết kế và ghi vào [`progress-and-mastery.md`](../progress-and-mastery.md).
