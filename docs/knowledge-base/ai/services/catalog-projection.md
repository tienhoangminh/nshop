# Catalog Projection (Kafka `catalog-projection` → MongoDB / Elasticsearch / Redis)

> Topic: Read-model synchronization · Components: `nShop.Catalog.SyncService`, `nShop.Infrastructure.KafkaPullService`, `nShop.Catalog.SyncService.MongoDb`, `nShop.Catalog.ReadModels.MongoDb`, `nShop.Core/Projection*` · Last verified: 2026-12-14 · Status: Verified (re-verified in Phase 3 with runtime scenarios)
> Related: [catalog-relay](./catalog-relay.md) (producer), [catalog-write](./catalog-write.md) (reader of these stores), [data-stores](../data-stores.md), [CATALOG-RELAY-OPERATIONS.md §Projection consumer](../../../../Apis/Catalog/CATALOG-RELAY-OPERATIONS.md), **deep dive: [learning Topic 01](../../learning/01-projection-idempotency-ordering-consistency.md)**

## Responsibility and boundaries

- **Owns:** writing the Catalog read models: MongoDB `Catalog.ProductDto` and `Catalog.CategoryDto`, the Elasticsearch
  index `productindexdocument`, and Redis keys `CatalogApi:<ProductDto FullName>:<id>`.
- **Process:** `nShop.Catalog.SyncService`, a .NET Worker with no HTTP endpoint. **The AppHost does not start it** (KL-18).
- **Reusable piece:** `KafkaPullServiceWorker` is a generic consumer in `Infrastructure/`. It has no Catalog-specific code;
  the Catalog behavior is injected through delegates in the options.
- **Readers:** the Catalog API reads MongoDB through `MongoDbReadModelSyncDataReader<T>` and reads Elasticsearch directly.
  **Nothing reads Redis** (the Catalog API has no Redis client).

## Entry points and classes

| Class | Location | Role |
| --- | --- | --- |
| Host | `Apis/Catalog/nShop.Catalog.SyncService/Program.cs:1-38` | Worker host. Calls `AddAppDefaults` and configures the worker (`:5-23`), MediatR with `TaskWhenAllPublisher` (`:25-29`), AutoMapper, Redis (`:32`), MongoDB (`:34`), and Elasticsearch (`:35`). |
| `KafkaPullServiceWorker` | `Infrastructure/nShop.Infrastructure.KafkaPullService/KafkaPullServiceWorker.cs` | Reconnect loop (`ExecuteAsync`), sequential consume (`ConnectAndProcessMessagesAsync`), retry/DLQ (`ProcessOrDeadLetterMessageAsync`), DLQ envelope (`PublishToDlqAsync`), commit (`Commit`), decode and dispatch (`ProcessMessageAsync`), header checks (`ParseProjectionMetadata`) |
| `KafkaPullServiceWorkerOptions` / `KafkaPullServiceExtensions` | same folder | Option validation: attempts 1–100, topic ≠ DLQ topic, backoff bounds (`ValidateOnStart`) |
| `EventNotification` | `.../KafkaPullService/EventNotification.cs` | MediatR `INotification(object Event, ProjectionEventMetadata Metadata)` |
| `CatalogProjectionFailureClassifier` | `Apis/Catalog/nShop.Catalog.SyncService/CatalogProjectionFailureClassifier.cs:10-22` | Maps an exception to Permanent, Retryable, or Unclassified |
| `ReadModelSyncNotificationHandler` | `.../SyncService/Handlers/ReadModelSyncNotificationHandler.cs` | `ICatalogEvent` → `IReadModelSyncFactory.GetSyncEventHandler().HandleAsync` |
| `MongoDbReadModelSyncEventHandler` | `Apis/Catalog/nShop.Catalog.SyncService.MongoDb/MongoDbReadModelSyncEventHandler.cs` | Per-event MongoDB writes; root-creation idempotency |
| `ElasticsearchSyncNotificationHandler` | `.../SyncService/Handlers/ElasticsearchSyncNotificationHandler.cs` | Index, update, or delete the product document |
| `CacheSyncNotificationHandler` | `.../SyncService/Handlers/CacheSyncNotificationHandler.cs` | `IDistributedCache` set/remove for products |
| `ProjectionRevisionClassifier` | `nShop.Core/ProjectionRevisionClassifier.cs` | Pure revision state machine. **In production it is used only for creation validation.** |
| `ProjectionRootCreationClassifier` | `.../SyncService.MongoDb/ProjectionRootCreationClassifier.cs` | Classifies an existing document after a duplicate-key error on insert |
| `MongoDbReadModelSyncFactory` | `.../SyncService.MongoDb/MongoDbReadModelSyncFactory.cs` | Database `Catalog`; builds its **own** AutoMapper config from `CatalogEvent2DtoProfile` |

## Consume loop (per message)

These steps are in `KafkaPullServiceWorker.cs`:

1. The consumer config sets `EnableAutoCommit=false`, `EnableAutoOffsetStore=false`, and `AutoOffsetReset=Earliest`. It subscribes to **one** topic.
2. `Consume`, then `ProcessOrDeadLetterMessageAsync`, which retries up to `MaxProcessingAttempts` times with exponential backoff (`GetRetryDelay`).
3. `ProcessMessageAsync`:
   - parse the headers `x-event-id` (GUID), `x-stream-id` (must equal the message key), and `x-stream-revision` (ulong); failure throws `InvalidDataException`;
   - resolve the type from the `event-type` header (or the key), using `Type.GetType`, then `LoadEventType`, then an assembly scan, then the `IsSupportedEventType` check;
   - `JsonSerializer.Deserialize`, then `mediator.Publish(new EventNotification(evt, metadata))`.
4. On success, `Commit(offset+1)` for this partition only.
5. On failure, the exception is classified. **Permanent** goes straight to the DLQ; anything else is retried until attempts run out and then goes to the DLQ.
6. The DLQ write (`acks=all`, idempotent producer) is a JSON envelope keyed by the original key. Its fields are the source
   topic, partition, offset, key, and value; the headers (base64); the group; the attempt count; the failure category;
   the exception type and message; a UTC timestamp; and the event ID, stream ID, and revision. The offset is committed
   only after the DLQ write is confirmed. If the DLQ write fails, the exception propagates, the consumer is closed and
   reconnects, and the message is redelivered.

Failure categories (`CatalogProjectionFailureClassifier.cs`):

| Category | Exceptions |
| --- | --- |
| Permanent | `InvalidDataException`, `JsonException` |
| Retryable | `ProjectionRootCreationLegacyException`, `MongoConnectionException`, `MongoExecutionTimeoutException`, `RedisConnectionException`, `RedisTimeoutException`, Elastic `TransportException` |
| Unclassified (retried) | everything else, including `SyncHandlerException`, a generic `MongoException`, and the Elasticsearch handler's `InvalidOperationException` |

**Retryable and Unclassified are treated identically.** Both get the same bounded budget, and then the message is dead-lettered (`KafkaPullServiceWorker.cs:146`; KL-33). Only `Permanent` changes behavior: it skips retries.

## Dispatch: three concurrent handlers

`TaskWhenAllPublisher` invokes all `INotificationHandler<EventNotification>` handlers concurrently. The offset is committed
only if all three succeed (KL-14). The registration order is **Cache → Elasticsearch → ReadModel (Mongo)** (runtime-checked).
When more than one handler fails, only the first exception in that order is classified (KL-32).

| Event | MongoDB (`MongoDbReadModelSyncEventHandler`) | Elasticsearch | Redis |
| --- | --- | --- | --- |
| CategoryCreated | `InsertOne` with `ProjectionRevision=0`, `LastEventId`; duplicate key → classify | ignored | ignored |
| CategoryUpdated / Published / Unpublished | `UpdateOne` by `Id` (no revision guard) | ignored | ignored |
| ProductCreated | `InsertOne` + duplicate classification | `IndexAsync` | `SetAsync` (no TTL) |
| **ProductUpdated** | **Misrouted to create → `InvalidDataException` → DLQ** (KL-11) | `IndexAsync` (the update branch is unreachable, KL-12) | `SetAsync` |
| ProductPublished / Unpublished | `UpdateOne` `State` | ignored | `RemoveAsync` |
| ProductDeleted (never emitted) | **throws** "Unhandled event" | `DeleteAsync` | sets empty bytes (KL-16) |
| VariationDimensionAdded | `AddToSet` (throws if not modified, KL-15) | ignored | `RemoveAsync` |
| VariantCreated / Updated / PriceChanged | `AddToSet` / positional `Set` (throws if not modified, KL-15) | ignored | `RemoveAsync` |
| VariationDimensionUpdated / ValuesChanged, VariantPublished / Unpublished | **throws** "Unhandled event" (these are never emitted by current commands) | ignored | `RemoveAsync` |

Root-creation idempotency (`Apis/Catalog/nShop.Catalog.SyncService.MongoDb/MongoDbReadModelSyncEventHandler.cs:127-158`, `:294`, `:488`):

- validate that `EventId` ≠ empty, that `StreamId` == root ID, and that the revision classifier returns `InitialCreation` (revision 0 + matching created event);
- `InsertOne`; on `DuplicateKey`, check that the conflict is on the `_id` index (`TryIdentifyRootDuplicate`) and load the existing document;
- `ProjectionRootCreationClassifier` decides: `Duplicate` or `Stale` → OK (no-op); `LegacyUnknown` (revision −1) → Retryable exception; `IntegrityViolation` → `InvalidDataException` (DLQ).

## Example trace: `ProductCreatedEvent`

The relay ([catalog-relay](./catalog-relay.md)) produces key = product GUID, the raw JSON, and headers. The worker
validates the headers, resolves `nShop.Catalog.DomainEvents.ProductCreatedEvent` (`LoadEventType` searches the assembly
containing `SystemStartedIntegrationEvent`, which is `nShop.Catalog.Abstractions`), and publishes the notification.
In parallel:

- MongoDB inserts `ProductDto` with `ProjectionRevision=0`;
- Elasticsearch indexes `{Id, TenantId, Name, Slug, Description}`;
- Redis sets the serialized `ProductDto`.

When all three succeed, the offset is committed.

## Configuration

| Key | Default (appsettings / code) | Note |
| --- | --- | --- |
| `ConnectionStrings:event-bus` | `localhost:9092` (`appsettings.json`) | Required |
| `Kafka:GroupId` / `Kafka:Topic` / `Kafka:DlqTopic` | `catalog-api-consumer` / `catalog-projection` / `catalog-projection-dlq` | Required (`Program.cs` throws when missing) |
| `Kafka:Retry:MaxProcessingAttempts` / `InitialBackoffMilliseconds` / `MaxBackoffMilliseconds` | 3 / 250 / 5000 | Validated on start |
| `SyncHandlerType` | `MongoDb` | Any other value → `NotSupportedException` (`Apis/Catalog/nShop.Catalog.SyncService/RegistrationExtensions.cs:9-19`) |
| `ConnectionStrings:catalog-mongo-db` | — | **Not in appsettings**; must be supplied |
| `ConnectionStrings:elasticsearch` | — | **Not in appsettings.** Used directly as a URI unless `IsExternalServiceMode == "false"` |
| `ConnectionStrings:redis` | — | **Not in appsettings**; the AppHost resource name is `cache` (KL-18) |

## Tests

| File | Covers | Docker |
| --- | --- | --- |
| `Tests/nShop.Catalog.SyncService.Tests/KafkaPullService/KafkaPullServiceWorkerTests.cs` (22) | Commit-after-success, retry, DLQ envelope, cancellation, DLQ failure, commit failure, concurrent handler failure, the classifier | no (fake consumer/producer) |
| `.../ProjectionRevisionClassifierTests.cs` (17) | All revision states | no |
| `.../ProjectionRootCreationClassifierTests.cs` (8) | Duplicate, stale, legacy, and integrity outcomes | no |
| `Tests/nShop.Catalog.MongoDb.IntegrationTests/MongoDbRootCreationTests.cs` (11) | Real MongoDB root insert, duplicates, concurrency, legacy BSON | yes (`mongo:7.0`) |

`nShop.Catalog.SyncService.Tests` passed 56/56 on 2026-12-14 (run with an isolated nuget.org config, see [build-test-run](../build-test-run.md)).
The Docker-based tests were not run (Docker was unavailable).

**Gaps:**

- No tests cover non-creation events (updates, variants, publish) against MongoDB, Elasticsearch, or Redis; this is why KL-11 went unnoticed.
- There is no end-to-end relay → SyncService test.
- `Mongo_failure_propagates_from_the_read_model_handler` passes for the wrong reason (KL-35).

The runtime scenarios S1–S8 are in `docs/knowledge-base/tools/verification/topic-01-projection/`.

## Known limitations

KL-11, KL-12, KL-13, KL-14, KL-15, KL-16, KL-18, KL-19, KL-20, KL-32, KL-33, KL-34, KL-35, KL-36, KL-40 (host startup blocked while the topic is idle).

Consumer mechanics (offsets, rebalances, retry, DLQ, hosting) are covered in depth in [learning Topic 03](../../learning/03-kafka-consumers-retry-dlq.md).
