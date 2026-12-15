# Module 10 — Observability, vận hành và phục hồi

> **Mức:** L2 — Supporting · **Trạng thái:** Source-verified; runtime-confirmed chỉ ở phạm vi harness/ghi chú lịch sử · **Cập nhật:** 2026-12-15
>
> **Mandatory prerequisites:** [M01 — Hệ thống nShop](./01-he-thong-nshop-va-kien-truc.md)
>
> **Recommended background:** M02–M09 tùy phần; OpenTelemetry/logging/metrics/tracing cơ bản
>
> **Liên kết:** [Dossier tiếng Anh: Topic 10](../../learning/10-observability-and-operations.md) · [AI cross-cutting](../../ai/cross-cutting.md) · [AI investigation-playbooks](../../ai/investigation-playbooks.md) · [AI configuration-map](../../ai/configuration-map.md)

## 1. Mục tiêu học tập

1. Phân biệt logs, metrics, traces, health checks và vai trò từng loại trong vận hành.
2. Trace telemetry defaults của nShop web/worker và Aspire local topology.
3. Đọc outbox metrics, hiểu blind spot và failure playbook cho các sự cố chính.
4. Đánh giá gap vận hành: async tracing, pipeline metrics, health dependency/progress blindness, retention, deployment/CI.
5. Thiết kế observability/alerts/SLO cho một pipeline mới mà không bịa số đo.

## 2. Mental model: quan sát hệ thống phân tán

- **Logs:** sự kiện chi tiết theo thời gian, dùng điều tra nguyên nhân; cần cấu trúc/context (correlation/event id/tenant an toàn).
- **Metrics:** chuỗi số tổng hợp theo thời gian (counter/gauge/histogram), dùng alert/SLO; cần hiểu cardinality/nhãn.
- **Traces:** quan hệ span cha-con qua các hop, đo latency/đường đi; cần propagation context qua mọi hop (kể cả async).
- **Health checks:** trạng thái sẵn sàng/sống; cần kiểm tra dependency/progress nếu muốn dùng cho orchestration/alert.

```mermaid
flowchart LR
  subgraph Catalog[Catalog]
    CATAPI[Catalog API]
    RELAY[Relays]
    SYNC[Catalog SyncService]
  end
  subgraph Inventory[Inventory]
    INVAPI[Inventory API<br/>JWT + handlers + outbox]
  end
  subgraph Telemetry[Telemetry pipeline]
    OTEL[OpenTelemetry defaults<br/>logs / metrics / traces]
    OTLP[OTLP exporter nếu có OTEL_EXPORTER_OTLP_ENDPOINT]
    ASPIRE[Aspire local dashboard / collector]
  end
  CATAPI --> OTEL
  RELAY --> OTEL
  SYNC --> OTEL
  INVAPI --> OTEL
  OTEL --> OTLP --> ASPIRE
```

**Hiện trạng Source-verified:**

- Web apps (`ServiceDefaults`): OTel logging + metrics (ASP.NET Core, HttpClient, runtime) + tracing (ASP.NET Core, HttpClient; gRPC client instrumentation bị comment) + service discovery + standard HTTP resilience + health check `self`.
- Worker (`AppDefaults`): OTel logging + metrics (runtime) + tracing (HTTP/gRPC client, AlwaysOnSampler trong Development); service discovery/resilience; **không** có health check HTTP host.
- Exporter OTLP chỉ bật khi có `OTEL_EXPORTER_OTLP_ENDPOINT`; Aspire local set biến này.
- **Không có `ActivitySource` tùy chỉnh**; không truyền trace context qua EventStoreDB metadata/outbox/Kafka headers; Kafka headers không có `traceparent` (KL-46).
- Relay/consumer log event ID/stream/topic/partition/offset; structured `ILogger`; log không chứa payload nhạy cảm theo README Inventory (cần kiểm tra khi thêm log).

## 3. Metrics, health và blind spots

### 3.1 Inventory outbox meter

Meter `nShop.Inventory.Outbox` cung cấp:

- counters: publish success/failure, retry, quarantine;
- histogram: publish duration;
- gauges: pending, oldest pending age, quarantined count.

**Semantics/limits:**

- Publish success = `IEventBus.PublishAsync` hoàn tất; failure = Kafka publish lỗi; duration chỉ đo Kafka call. PostgreSQL failure khi update `published_at` không tính là Kafka failure.
- Gauges là snapshot PostgreSQL held in process memory, refresh sau batch; mỗi replica export bản sao cùng global snapshot → **đừng cộng gauges giữa các replica**; counters/histogram process-local có thể aggregate.
- Batch throw (ví dụ PostgreSQL down) khiến gauges giữ giá trị cũ vô thời hạn → alert theo age có thể không fire (KL-47); cần alert/log bổ sung + SQL/health check.
- `AddMetrics` chỉ đăng ký meter Inventory trong `Inventory.Api/Program.cs`; Catalog relay/consumer chưa có metrics chuyên biệt cho lag/parked/retry/DLQ (KL-46).

### 3.2 Health endpoints

- `MapDefaultEndpoints` map `/health`/`/alive` **chỉ trong Development**; hiện chỉ có check `self` (luôn healthy nếu process sống) → không phản ánh PostgreSQL/Kafka down (KL-48).
- Catalog API không gọi `MapDefaultEndpoints`; SyncService không có HTTP host.
- Health hiện không cover relay subscription, consumer loop (KL-40), outbox progress. Production cần readiness/liveness/dependency/progress checks và endpoint an toàn (internal/authorized).

```mermaid
flowchart TB
  H[Health check hiện tại] --> S[self check]
  S --> OK[Healthy nếu process sống]
  P[PostgreSQL down] -. không kiểm tra .-> OK
  K[Kafka down] -. không kiểm tra .-> OK
  R[Relay/consumer stalled] -. không kiểm tra .-> OK
  O[Outbox backlog] -. không kiểm tra .-> OK
```

## 4. Failure playbooks và recovery

### 4.1 Catalog reads stale/NotFound

1. SyncService có chạy/connect Kafka không? AppHost không auto-start SyncService (KL-18); kiểm tra `catalog-api-consumer` logs.
2. Event đã append EventStoreDB? Kiểm tra stream `<aggregate-guid>`.
3. Relay đã produce? Tìm log “Successfully relayed projection event” hoặc event bị park.
4. Consumer đã DLQ? Kiểm tra envelope `FailureCategory`/`ExceptionType`; `InvalidDataException` trên `ProductUpdatedEvent` là KL-11 dự kiến.
5. Mongo đúng nhưng ES/Redis lệch → partial failure KL-14/KL-32.
6. Burst DLQ sau outage → KL-33; replay/rebuild cần tooling chưa có.

### 4.2 Relay không publish/park

Kiểm tra `Catalog:EventRelay:*StartFrom` (missing → startup validation fail); log reconnect/settings drift; lý do park theo decision table; broker down → Nack/Retry + timeout mismatch KL-39; tuân thủ `CATALOG-RELAY-OPERATIONS.md` trước replay/reset/delete group.

### 4.3 Inventory request lỗi

Dùng bảng status → nguyên nhân trong [AI investigation-playbooks](../../ai/investigation-playbooks.md): Unauthenticated (JWT/actor/claims/context), PermissionDenied (tenant/actor/permission/System), Unavailable (authority/resolver timeout), AlreadyExists (idempotency conflict), FailedPrecondition (insufficient stock/state/retry Release/Fulfill), NotFound (tenant-scoped missing), Internal (DB/migration/unique error). Kiểm tra logs “Inventory operation failed”; không lộ chi tiết nội bộ cho client.

### 4.4 Outbox backlog/quarantine

```mermaid
flowchart TD
  A[Outbox tăng/không publish] --> B{Kiểm tra row pending/quarantined}
  B -->|Quarantined| C[Đọc last_error, phân biệt poison vs outage]
  C --> D{Outage Kafka kéo dài?}
  D -->|Có| E[Message hợp lệ bị quarantine, cần runbook replay thủ công]
  D -->|Không| F[Poison/contract, sửa payload/code]
  B -->|Pending tăng, không quarantine| G{Kiểm tra gauges?}
  G -->|Gauges đứng yên| H[Batch throw/DB down, xem log + SQL trực tiếp KL-47]
  G -->|SQL pending tăng| I[Throughput/claim/DB/lock, batch size 1 + metrics aggregate KL-37]
  B -->|Adjust/Return/Transfer không có event| J[KL-23: không ghi outbox theo scope hiện tại]
```

## 5. Local run, cấu hình và production perspective

- Aspire AppHost khởi chạy PostgreSQL, EventStoreDB (insecure dev), Kafka + UI, Elasticsearch, MongoDB, Redis; start Catalog API/Inventory API; **không** start SyncService. Connection strings inject qua `WithReference`.
- Cấu hình chính: `eventstore`, `event-bus`, `catalog-mongo-db`, `elasticsearch`, `redis`/`cache` (mismatch KL-18), `inventory-db`, `Catalog:EventRelay:*`, `Kafka:*`, `Authentication:Authority/Audience`, `OTEL_EXPORTER_OTLP_ENDPOINT`; xem [AI configuration-map](../../ai/configuration-map.md).
- Dev secret `pg-username`/`pg-password` (`admin`/`secret`) committed trong `nShop.AppHost/appsettings.json`; EventStoreDB chạy `EVENTSTORE_INSECURE=true`, Kafka không SASL/TLS. Đây là development-only weakening, không dùng production.
- Chưa có CI/CD, Dockerfile, production deployment manifest, secrets manager/identity provider production; health checks chưa dependency-aware; chưa có SLO/alert rules trong repo.
- Production perspective cần: SLO theo hop (gRPC latency/error, relay lag/parked, consumer lag/DLQ, outbox age/quarantine, DB lock/contention), distributed trace propagation (EventStoreDB/outbox/Kafka), structured log correlation, health/readiness, runbooks/replay tooling, backup/DR, migration job, security/secret management, capacity/cost monitoring.

## 6. Bài tập và rubric

### Level 1 — Hiểu

1. Phân biệt logs/metrics/traces/health; mỗi loại trả lời câu hỏi gì trong sự cố nShop?
2. Vì sao outbox gauges có thể đứng yên khi PostgreSQL down? Điều này ảnh hưởng alert thế nào?
3. Vì sao health check `self` không đủ cho readiness của Inventory?

### Level 2 — Phân tích

1. Với sự cố “Catalog read trả NotFound sau khi CreateProduct thành công”, liệt kê thứ tự kiểm tra và log/store/metric cần xem; chỉ ra 3 nguyên nhân có thể.
2. Cho số liệu giả định: 2 Inventory replica, mỗi replica export outbox gauge. Giải thích cách aggregate metrics đúng/sai và cách phát hiện gauge stale.
3. Trace một trace/span nếu request Catalog đi qua gRPC → EventStoreDB → Kafka → SyncService: chỉ ra chỗ nào bị mất trace context hiện tại (KL-46) và cách bổ sung.

### Level 3 — Thiết kế

1. Thiết kế dashboard/alert/SLO cho toàn bộ pipeline Catalog write→read và Inventory reserve→outbox→Kafka. Nêu metric, label cardinality, ngưỡng/điều kiện, runbook liên kết.
2. Thiết kế distributed tracing cho async hops (EventStoreDB metadata/outbox payload/Kafka headers) đảm bảo tương thích schema, bảo mật/tenant, sampling và chi phí. Nêu test/rollout.

### Level 4 — Chuyển giao

1. Một hệ thống có 5 service, outbox, Kafka và 3 read store; thiết kế observability stack + incident response có thể phân biệt outage vs poison, duplicate vs loss, read model divergence mà không log dữ liệu nhạy cảm.
2. Thiết kế deployment/readiness plan cho nShop lên môi trường staging/production: migration job, secret/identity, health, rollout/canary, backup, SLO; liệt kê giả định chưa có bằng chứng.

### Rubric

Dùng rubric chung [Learning roadmap §5](../learning-roadmap.md). Điểm tối thiểu: Level 1 phân biệt signal/gap; Level 2 nêu đúng playbook/KL-46/47/48; Level 3 có metric/label/runbook/trace design; Level 4 có deployment/SLO/assumptions rõ.

## 7. Tự kiểm tra nhanh

- [ ] Tôi biết 4 loại telemetry và giới hạn của mỗi loại trong nShop.
- [ ] Tôi giải thích được outbox gauge semantics/blind spot.
- [ ] Tôi chạy được playbook điều tra Catalog/Inventory failure bằng log/store/metric.
- [ ] Tôi biết các gap production: tracing, health, CI/CD, secret/identity, retention.
- [ ] Tôi đã ghi kết quả bài tập vào [`progress-and-mastery.md`](../progress-and-mastery.md).
