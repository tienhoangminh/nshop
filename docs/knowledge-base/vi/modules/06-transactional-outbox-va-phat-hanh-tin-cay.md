# Module 06 — Transactional Outbox và phát hành tin cậy

> **Mức:** L1 — Core · **Trạng thái:** Source-verified; một phần hành vi đã có Test-asserted/harness historical; không chạy lại trong mission này · **Cập nhật:** 2026-12-15
>
> **Mandatory prerequisites:** [M03 — Kafka](./03-kafka-va-giao-tiep-bat-dong-bo.md), [M05 — Giao dịch & đồng thời](./05-giao-dich-dong-thoi-va-idempotent-api.md)
>
> **Recommended background:** [M01](./01-he-thong-nshop-va-kien-truc.md), [M02](./02-event-sourcing-cqrs-eventstoredb.md) để so sánh event-store relay
>
> **Liên kết:** [Dossier tiếng Anh: Topic 05](../../learning/05-transactional-outbox.md) · [AI inventory](../../ai/services/inventory.md) · [ConcurrencyStrategy.md](../../../../Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/ConcurrencyStrategy.md)

## 1. Mục tiêu học tập

1. Giải thích dual-write problem và vì sao `DB commit + Kafka publish` riêng lẻ không đủ.
2. Giải thích transactional outbox và atomicity boundary.
3. Trace outbox từ insert trong transaction đến claim, publish, mark published, retry/quarantine.
4. Hiểu lease, fencing, at-least-once duplicate windows, `SKIP LOCKED`, backoff và metrics.
5. So sánh outbox với Catalog event-store relay; nhận diện KL-24, KL-37, KL-38, KL-21.

## 2. Dual-write problem

Nếu handler làm hai việc riêng lẻ:

1. Ghi state vào PostgreSQL rồi commit.
2. Publish message sang Kafka.

thì luôn có cửa sổ lỗi:

- Commit DB xong rồi crash trước khi publish → **mất event** (state đã đổi nhưng downstream không biết).
- Publish xong rồi DB rollback/lỗi → **event ma** (downstream thấy event không tồn tại).
- Không thể dùng distributed transaction/2PC giữa PostgreSQL và Kafka đơn giản, và 2PC cũng có chi phí/khả dụng riêng.

**Transactional outbox** giải quyết bằng cách ghi **outbox row trong cùng transaction DB** với business state. Sau commit, một background publisher đọc outbox và publish; nếu crash giữa chừng, row vẫn còn để retry. Vì publish sau commit nên đổi lại là **at-least-once** (có thể duplicate, không mất nếu outbox được xử lý đúng).

```mermaid
flowchart LR
  subgraph Bad[Không dùng outbox]
    B1[Commit PostgreSQL] -->|crash| B2[Mất event]
    B3[Publish Kafka] -->|DB lỗi/rollback| B4[Event ma]
  end
  subgraph Good[Transactional outbox]
    T[BEGIN transaction] --> S[Update business state]
    S --> O[Insert outbox_messages]
    O --> C[COMMIT]
    C --> P[Publisher đọc outbox]
    P --> K[Publish Kafka]
    K --> M[Mark published]
    K -. lỗi .-> R[Retry/backoff/quarantine]
  end
```

## 3. Outbox trong Inventory: cấu trúc và flow

### 3.1 Ghi outbox trong transaction nghiệp vụ

Các handler ghi outbox chỉ gồm: Receive, Reserve, Release, Fulfill. Adjust/Return/Transfer có movement nhưng không ghi integration event (KL-23 documented scope). Outbox row chứa:

- `MessageId = EventId` (stable ID để consumer dedup);
- `EventType = FullName` của integration event;
- JSON payload;
- `CreatedAt`, `PublishedAt`, `AttemptCount`, `NextAttemptAt`, `DeadLetteredAt`, `LastError`, `LeaseId`, `LeaseUntil` (tùy schema/migration);
- index `ix_outbox_messages_pending` cho các row chưa publish/chưa quarantine.

Publisher chạy `OutboxPublisherBackgroundService`; mỗi vòng đời đọc một batch = 1 message (`const BatchSize = 1` trong `OutboxPublisher`) để giảm queue aging.

### 3.2 Claim, lease, publish, fence

```mermaid
sequenceDiagram
  autonumber
  participant SEC as Security/Handler
  participant DB as PostgreSQL
  participant PUB as OutboxPublisher
  participant K as Kafka
  participant OLD as Publisher instance cũ

  SEC->>DB: BEGIN, business change + INSERT outbox, COMMIT
  loop mỗi message pending
    PUB->>DB: SELECT due row FOR UPDATE SKIP LOCKED
    PUB->>DB: UPDATE lease_until = now+60s, lease_id = new, COMMIT
    PUB->>K: PublishAsync(EventId, message)
    alt publish thành công
      K-->>PUB: delivery report
      PUB->>DB: UPDATE published_at WHERE lease_id = new
    else publish lỗi
      PUB->>DB: attempt+1, next_attempt_at=backoff, last_error, nếu attempt>=10 set dead_lettered_at (fenced by lease_id)
    end
  end
  Note over PUB,OLD: Nếu lease 60s hết hạn khi producer timeout 300s, instance khác có thể reclaim row,
  OLD->>DB: UPDATE bị từ chối vì lease_id đổi (fencing)
  OLD->>K: Tuy nhiên publish cũ vẫn có thể đã/đang đến Kafka → duplicate
```

**Chi tiết quan trọng:**

- `FOR UPDATE SKIP LOCKED` cho phép nhiều publisher instance claim các row khác nhau mà không block toàn bộ table; batch size 1 giảm batch aging nhưng tăng tần suất DB round-trip.
- Lease 60 giây cố định, **không gia hạn**. Kafka/librdkafka `message.timeout.ms` mặc định 300 giây nên một publish chậm có thể vượt lease → replica khác reclaim → cả hai publish cùng `EventId` (KL-24). Fencing bảo vệ việc ghi DB (`published_at`/failure update của instance cũ bị từ chối), **không** ngăn Kafka nhận duplicate.
- Lease tính bằng đồng hồ từng app host; clock skew có thể làm expiry lệch (Inference/risk).
- Quarantine sau 10 attempt (không phải theo thời gian); backoff tăng dần `min(300, 2^attempts)` giây. Outage Kafka kéo dài có thể quarantine message hợp lệ; quarantine là terminal và không có requeue tool trong repo (KL-38). Row published/quarantine không bị xóa (KL-37).

### 3.3 Deserialization whitelist và quarantine

Publisher deserialize payload bằng whitelist 4 integration event types. Type lạ hoặc JSON lỗi → quarantine ngay (poison). Type hợp lệ nhưng publish lỗi tạm thời → retry/backoff. Catalog SyncService khác ở chỗ `Permanent` đi thẳng DLQ; chỉ `Retryable`/`Unclassified` dùng chung retry budget (xem Module 04).

## 4. So sánh Outbox và EventStoreDB Relay

| Khía cạnh | Catalog event-store relay | Inventory transactional outbox |
| --- | --- | --- |
| Nguồn sự thật | EventStoreDB stream; event *là* state | PostgreSQL rows; event là derived outbox row |
| Atomicity | Một append stream | Một transaction gồm business tables + outbox row |
| Cơ chế publish | Persistent subscription trên `$all` | Polling table với `SKIP LOCKED` + lease |
| Ordering | Key = stream ID; retry/park có thể lệch (KL-17/39) | Key = event type → không per-entity ordering (KL-21); outbox retry/multi-replica cũng lệch |
| Failure | Park/retry EventStoreDB | Retry/backoff/quarantine outbox; fencing DB update |
| Vận hành | Subscription groups/settings, parked events, replay runbook | Outbox rows, lease timeout, quarantine SQL replay, table growth |

**Trade-off:** Event-store relay tận dụng log sự kiện có sẵn, nhưng phụ thuộc semantics subscription và broker timeout. Outbox tường minh, dễ lý luận atomicity với DB, nhưng thêm bảng, publisher loop, lease/fencing, retention và vận hành.

## 5. Design decisions, production perspective và limitations

- **Outbox row không có tenant filter:** publisher chạy với tenant `Guid.Empty` và claim xuyên tenant; đây là deliberate vì mỗi outbox payload mang TenantId; bảo mật publisher là process-level, không dùng EF global filter. Cần đảm bảo payload không bị lộ qua log/metrics.
- **At-least-once + consumer dedup:** downstream chưa có consumer trong repo; khi thêm consumer phải dedup theo `EventId`/MessageId.
- **Retention:** hiện không xóa published rows/idempotency records; metrics aggregate toàn table mỗi batch → table growth làm query chậm (KL-37, performance impact là Inference chưa đo).
- **Quarantine/replay:** cần tool/runbook (hiện chỉ có SQL thủ công mô tả trong Inventory README, không có tool tự động); chỉnh sửa row phải giữ stable EventId/payload.
- **Lease/timeout:** muốn giảm duplicate cần align lease với publish timeout hoặc gia hạn lease/cơ chế heartbeat; cần đo/benchmark.
- **Key/partition:** nếu cần ordering theo balance/reservation, đổi Kafka key và xem xét hot partition/partition count; event type key hiện tại tiện làm type discriminator nhưng hạn chế ordering.

## 6. Failure scenarios

| Kịch bản | Hành vi hiện tại | Recovery / bài học |
| --- | --- | --- |
| Crash sau DB commit trước publish | Outbox row còn pending; background publisher claim lại | Không mất event; có thể duplicate nếu publish đã xảy ra trước crash |
| Publish thành công nhưng mark published fail | Row vẫn pending; retry publish lần nữa | Duplicate; consumer cần idempotent |
| Broker outage kéo dài | Retry backoff; sau 10 attempts quarantine message hợp lệ | Phân biệt outage vs poison; cần alert/requeue |
| Lease hết hạn khi publish chậm (≥2 replicas) | Replica khác reclaim; cả hai publish; fencing ngăn update DB bởi instance cũ | Duplicate cùng MessageId; cần dedup và chỉnh lease/timeout |
| DB unavailable | Publisher không claim được; gauges có thể đứng yên (KL-47) | Alert dựa trên DB trực tiếp/health; xem Module 10 |
| Poison row JSON lạ | Quarantine ngay; không retry | Audit log/metric; quy trình xử lý thủ công |

## 7. Bài tập và rubric

### Level 1 — Hiểu

1. Giải thích dual-write problem bằng 2 kịch bản crash khác nhau.
2. Vì sao ghi outbox trong cùng transaction giải quyết mất event nhưng lại sinh at-least-once?
3. Lease và fencing khác nhau thế nào? Fencing bảo vệ điều gì, không bảo vệ điều gì?

### Level 2 — Phân tích

1. Trace một `ReceiveStock` từ transaction commit đến Kafka publish thành công; nêu các cột/trạng thái thay đổi và nơi có thể xảy ra duplicate.
2. Với cấu hình lease 60s, Kafka timeout 300s, 2 replica: mô tả timeline một publish chậm 120s và hệ quả cuối cùng. Chỉ ra hai cách giảm duplicate.
3. Tìm trong source các event type được whitelist; giải thích chuyện gì xảy ra nếu rename class integration event.

### Level 3 — Thiết kế

1. Thiết kế outbox cho một service mới với yêu cầu: cần ordering theo `orderId`, throughput 10x hiện tại, multi-replica, DLQ/requeue, retention. Nêu schema/index, batch/claim, key/partition, lease/timeout, metrics/alert và migration.
2. So sánh outbox polling với CDC/Debezium cho Inventory. Nêu điều kiện chọn, vận hành, latency, ordering, schema evolution và rủi ro.

### Level 4 — Chuyển giao

1. Một hệ thống thanh toán cần gửi email sau khi giao dịch commit nhưng email không được làm fail giao dịch. Thiết kế outbox và consumer email idempotent; nêu failure/retry/observability và khi nào không cần outbox (ví dụ chấp nhận best-effort log).
2. Thiết kế cơ chế publish an toàn giữa 3 service không dùng chung database, chỉ có Kafka/HTTP; so sánh outbox + Kafka, saga/transactional messaging và event sourcing; bảo vệ lựa chọn của bạn.

### Rubric

Dùng rubric chung [Learning roadmap §5](../learning-roadmap.md). Điểm tối thiểu: Level 1 giải thích đúng dual-write/lease/fencing; Level 2 trace đúng cột/trạng thái/KL-21/24/37/38; Level 3 có schema, vận hành, alternative; Level 4 bảo vệ được quyết định và trường hợp không cần outbox.

## 8. Tự kiểm tra nhanh

- [ ] Tôi giải thích được vì sao outbox cần cùng transaction với business state.
- [ ] Tôi mô tả được claim/lease/publish/fence/retry/quarantine.
- [ ] Tôi biết vì sao outbox vẫn có duplicate và cách xử lý.
- [ ] Tôi so sánh được outbox với Catalog relay.
- [ ] Tôi đã ghi kết quả bài tập vào [`progress-and-mastery.md`](../progress-and-mastery.md).
