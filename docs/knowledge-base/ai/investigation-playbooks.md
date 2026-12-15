# Investigation Playbooks

> Topic: Symptom → where to look, in order · Last verified: 2026-12-14 · Status: Drafted (derived from the code paths; not exercised against a running system)
> Related: [known-limitations](./known-limitations.md), [CATALOG-RELAY-OPERATIONS.md](../../../Apis/Catalog/CATALOG-RELAY-OPERATIONS.md)

Each playbook lists the checks to run in order. Stop as soon as one check explains the symptom.

## P1: A Catalog read returns `NotFound` or stale data after a successful command

1. Is SyncService running and connected? It is not started by the AppHost (KL-18). Check its logs for "Connection to Kafka" and "Committed source offset".
2. Was the event appended? Read the EventStoreDB stream `<id>` (the stream name is the GUID string).
3. Did the projection relay produce it? Look for the "Successfully relayed projection event" log or a parked event (group `catalog-projection`).
4. Did SyncService send it to the DLQ? Inspect `catalog-projection-dlq` for the envelope's `FailureCategory`/`ExceptionType`.
   An **`InvalidDataException` on a `ProductUpdatedEvent` is the expected outcome of KL-11.**
5. Is it a variant or dimension event with `ModifiedCount == 0`? See KL-15.
6. If MongoDB is correct but Elasticsearch or Redis differs, see KL-14 (concurrent handlers, partial failure).
7. A burst of DLQ records right after a store outage means valid messages were dead-lettered once the retry budget ran out (KL-33). A DLQ category of `Unclassified` can hide a `Permanent` Mongo error (KL-32). Use the envelope's `exceptionType` with care.

Code: `Apis/Catalog/nShop.Catalog.SyncService.MongoDb/MongoDbReadModelSyncEventHandler.cs`, `Infrastructure/nShop.Infrastructure.KafkaPullService/KafkaPullServiceWorker.cs`.

## P2: The Catalog relay is not publishing, or events are parked

1. Check the startup options: missing `Catalog:EventRelay:*StartFrom` fails `ValidateOnStart` (`Publishing/CatalogEventRelayExtensions.cs`).
2. Check the worker logs for "dropped … Reconnecting" or "configuration drift".
3. Find the park reason in the logs ("cannot be relayed … Reason"). Map it to the decision table in [catalog-relay](./services/catalog-relay.md#per-event-decision-table-both-handlers).
4. Kafka down → repeated `Nack(Retry)`. See KL-17 for the ordering consequences.
5. Follow the operations runbook before any replay, deletion, or recreation of a group.

## P3: A Catalog command returns `Internal` or an unexpected status

1. Map the status using `CatalogApi.CreateRpcException` (`Apis/Catalog/nShop.Catalog.Api/CatalogApi.cs:67-80`).
2. `Internal` with "Product has been modified…" means a concurrency conflict (KL-02a). Retry by reloading the aggregate.
3. `InvalidArgument` "Product not found" from a variant RPC means the product does not exist (KL-02b).
4. A non-`RpcException` from publish or unpublish is an aggregate rule violation, for example "Product is already published" (KL-02c).
5. Otherwise, check whether EventStoreDB is reachable (`ConnectionStrings:eventstore`).

## P4: An Inventory call fails

| Status | Likely cause | Check |
| --- | --- | --- |
| Unauthenticated | Missing/invalid JWT, missing/unknown/duplicate `actor_kind`, missing/invalid subject, or invalid execution context | Authority/audience/signing key (`Apis/Inventory/nShop.Inventory.Api/Program.cs`); `HttpInventoryActorContext.cs` |
| PermissionDenied | Missing/invalid/empty `tenant_id` claim; valid actor without the operation permission; System actor on a tenant operation | `HttpInventoryTenantContext.cs`; `Application/Authorization/AuthorizationBehavior.cs`; `InventoryRequestAuthorizationMap.cs` |
| Unavailable | Authorization authority/resolver unavailable or timed out (after retries) | `InventoryAuthorizer.cs`; check resolver registration/startup authority for the environment |
| AlreadyExists | Idempotency key or request ID reused with a different payload | `Apis/Inventory/nShop.Inventory.Application/OperationRequestFingerprint.cs`; `ReserveStockCommandHandler.cs` |
| FailedPrecondition | Insufficient available stock, or the reservation is not in the `Reserved` state (also returned for a retried release or fulfill, KL-22) | the handler in question |
| NotFound | Balance or reservation missing **for this tenant** after caller-tenant authorization succeeds (EF query filter) | `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/InventoryDbContext.cs` |
| Internal | Unexpected exception (DB down, missing schema KL-31, unique violation) | the "Inventory gRPC operation failed" log |

## P5: Inventory events are not appearing in Kafka, or the outbox queue is growing

1. Query `outbox_messages`. Rows where `published_at IS NULL AND dead_lettered_at IS NOT NULL` are quarantined; read `last_error`. Quarantine is terminal, and no requeue tool exists (KL-38). If `last_error` shows broker-unavailable errors, the message was **valid** and was quarantined because of the outage.
2. A growing `next_attempt_at` means Kafka publishing is failing (backoff up to 300 s, quarantine at 10 attempts).
3. Check the metrics `inventory.outbox.pending`, `inventory.outbox.oldest_pending_age`, and `inventory.outbox.quarantined.count`.
   **Do not trust flat gauges:** they refresh only after a completed batch and freeze when the batch throws, for example while PostgreSQL is unreachable (KL-47). Look for "Inventory outbox publisher batch failed" logs, and confirm the gauges with the SQL count of `published_at IS NULL AND dead_lettered_at IS NULL`.
4. Was the operation an Adjust, Return, or Transfer? Those emit no events (KL-23).
5. Pending rows growing while nothing fails is a **throughput** problem. Each replica claims one message per iteration (`BatchSize = 1`) and, after every message, runs a metrics aggregate over the whole `outbox_messages` table (`Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/OutboxPublisher.cs:17`, `:124-126`). Published rows are never deleted (KL-37), so this per-message cost grows with table size (Inference; not measured). A growing **table** with a flat pending count is KL-37 retention, not a backlog.
6. Code: `Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/OutboxPublisher.cs`, `Persistence/Repositories/OutboxMessageRepository.cs`.

## P6: The build or the tests fail

1. NU1100 → NuGet source mapping on the machine ([build-test-run](./build-test-run.md#known-environment-issue-2026-12-14)).
2. Integration tests hang or fail at fixture start → Docker is not available (Testcontainers).
3. The local SDK is 10.x but all projects target `net8.0`; the .NET 8 runtime is needed to run tests (**Inference**; Unverified).

## P7: The projection consumer is sending messages to `catalog-projection-dlq`

The worker retries in-line and writes to the DLQ when the failure is `Permanent` (attempt 1) or the attempt budget runs out (`Infrastructure/nShop.Infrastructure.KafkaPullService/KafkaPullServiceWorker.cs:142-185`). It commits the source offset only after the DLQ write is confirmed. Triage by the envelope's `FailureCategory`, `ProcessingAttempts`, `ExceptionType`, and `ErrorMessage` (`KafkaPullServiceWorker.cs:384-399`):

| Envelope | Likely cause | Next step |
| --- | --- | --- |
| `Permanent`, attempt 1, `InvalidDataException` on `ProductUpdatedEvent` | KL-11 (update misrouted to root creation) | Expected until KL-11 is fixed; Topic 01 §6.2 |
| `Permanent`, `InvalidDataException` "event type … not supported / could not be resolved" or "missing or invalid x-…" | Unknown or renamed event type (KL-05), or a producer that does not write the relay headers | Compare with the relay's headers in `ProjectionEventRelayHandler.cs`; check recent `DomainEvents` renames |
| `Permanent`, `JsonException` | Stored JSON no longer matches the class (property type change) | [change-impact-guide](./change-impact-guide.md) `DomainEvents` row |
| `Unclassified` at max attempts, `SyncHandlerException` | `ModifiedCount == 0` on a redelivery or no-op update (KL-15), or a missing root document (KL-36) | Check whether the create event was dead-lettered earlier |
| `Unclassified` or `Retryable` at max attempts, many in a burst | A store outage longer than the retry budget (KL-33); `Unclassified` can also mask a `Permanent` Mongo error (KL-32) | Check MongoDB, Elasticsearch, and Redis health for that window; plan a replay (no DLQ replay tool exists) |

Classifier: `Apis/Catalog/nShop.Catalog.SyncService/CatalogProjectionFailureClassifier.cs:10-25`. Consumer mechanics: [learning Topic 03](../learning/03-kafka-consumers-retry-dlq.md).
