# Catalog Event Relay (EventStoreDB `$all` → Kafka)

> Topic: Persistent-subscription relays · Components: `nShop.Catalog.Api/Publishing/*` · Last verified: 2026-12-14 · Status: Verified
> Related: [CATALOG-RELAY-OPERATIONS.md](../../../../Apis/Catalog/CATALOG-RELAY-OPERATIONS.md) (the authoritative operations runbook; this page does not repeat it), [catalog-write](./catalog-write.md), [catalog-projection](./catalog-projection.md), [messaging-map](../messaging-map.md)

## Responsibility and boundaries

The relay turns persisted Catalog domain events into Kafka messages without a dual write: the command handler only
appends to EventStoreDB, and the relay publishes afterward. It runs as a `BackgroundService` **inside the Catalog API
process**. There are two independent pipelines:

| Pipeline | Group (default) | Topic (default) | Payload |
| --- | --- | --- | --- |
| Integration | `catalog-integration` | `catalog` | AutoMapper-mapped `*IntegrationEvent` JSON |
| Projection | `catalog-projection` | `catalog-projection` | Raw EventStoreDB domain-event JSON, passed through unchanged |

## Entry points and classes

| Class | Location | Role |
| --- | --- | --- |
| `CatalogEventRelayExtensions.AddCatalogEventRelays` | `Apis/Catalog/nShop.Catalog.Api/Publishing/CatalogEventRelayExtensions.cs:9-39` | Binds and validates `Catalog:EventRelay` (both start positions are required and the group names must be distinct, checked by `ValidateOnStart`). Registers the singleton `EventStorePersistentSubscriptionsClient` and the hosted service. |
| `CatalogEventRelayHostedService` | `.../Publishing/CatalogEventRelayHostedService.cs:36-83` | Builds both handlers and workers, then runs them with `Task.WhenAll` |
| `EventStorePersistentSubscriptionWorker` | `.../Publishing/EventStorePersistentSubscriptionWorker.cs` | Reconnect loop (`RunAsync` `:34-97`). Creates the group or reuses it if it already exists (`EnsureSubscriptionGroupAsync` `:99-133`). Logs settings drift (`:135-181`). |
| `IntegrationEventRelayHandler` | `.../Publishing/IntegrationEventRelayHandler.cs:45-198` | Classify → deserialize → map → produce → ack |
| `ProjectionEventRelayHandler` | `.../Publishing/ProjectionEventRelayHandler.cs:37-155` | Classify → validate JSON → produce raw payload with metadata headers → ack |
| `CatalogEventTypeClassifier` | `.../Publishing/CatalogEventTypeClassifier.cs` | Ownership check: event type starts with `nShop.Catalog.DomainEvents.` |
| `IPersistentSubscriptionContext` | `.../Publishing/IPersistentSubscriptionContext.cs` | Ack/Nack seam used to fake the subscription in tests |
| `EventRelayOptions` | `.../Publishing/EventRelayOptions.cs` | Defaults and `TryParseStartPosition` (`Start`, `End`, or `commit:prepare`) |

## Subscription settings (as created)

These come from `Apis/Catalog/nShop.Catalog.Api/Publishing/EventStorePersistentSubscriptionWorker.cs:103-117`:

| Setting | Value |
| --- | --- |
| Target | `$all` (no server-side filter) |
| `resolveLinkTos` | false |
| `maxSubscriberCount` | 1 |
| Consumer strategy | `DispatchToSingle` |
| `messageTimeout` | 30 s |
| `maxRetryCount` | 10 |
| Buffers | live 500, history 500, read batch 20 |
| Checkpoint | after 1 s, bounds 1–10 |
| Client buffer size | 10 |

For an existing group, the settings are **never updated**; only drift is logged.

## Per-event decision table (both handlers)

| Condition | Action | Ref (integration / projection) |
| --- | --- | --- |
| Stream ID or event type starts with `$` | Ack (skip) | `Apis/Catalog/nShop.Catalog.Api/Publishing/IntegrationEventRelayHandler.cs:52-56` / `Apis/Catalog/nShop.Catalog.Api/Publishing/ProjectionEventRelayHandler.cs:45-49` |
| Empty event type | **Park** | `:58-65` / `:51-57` |
| Event type not in the `nShop.Catalog.DomainEvents.` namespace | Ack (belongs to another service) | `:67-74` / `:60-67` |
| CLR type not resolvable | **Park** | `:78-84` / `:71-77` |
| Type does not implement `ICatalogEvent` | **Park** | `:86-92` / `:80-86` |
| JSON deserialize fails or returns null | **Park** | `:95-116` / `:88-107` |
| *Integration only:* the mapping throws | **Park** | `:120-131` |
| *Integration only:* the event is deliberately not published (`IsIntentionallyNotPublished`) | Ack | `:133-141`, `:230-239` |
| *Integration only:* no mapping and not on the exclusion list | **Park** | `:144-147` |
| `ProduceAsync` succeeds | **Ack after the broker confirms** | `:174-180` / `:131-137` |
| `ProduceException` or another exception | `Nack(Retry)` | `:182-197` / `:139-154` |

**Integration mapping** (`Apis/Catalog/nShop.Catalog.Api/Publishing/IntegrationEventRelayHandler.cs:200-213`): CategoryCreated, CategoryUpdated, ProductUpdated
(checked before ProductCreated), ProductCreated, ProductPublished, ProductUnpublished, VariantPriceChanged, and
VariantUpdated. Integration event classes exist for `VariantPublished`/`VariantUnpublished`/`VariationDimensionAdded`,
but these domain events are on the exclusion list, so those integration events are never emitted.

## Kafka message format

| Field | Integration | Projection |
| --- | --- | --- |
| Key | EventStoreDB stream ID (the aggregate GUID) | same |
| Value | `JsonSerializer.Serialize(integrationEvent)` | Original EventStoreDB `Data` bytes as UTF-8 |
| `x-event-id` | EventStoreDB event UUID; also written into `IntegrationEvent.EventId` by reflection (`IntegrationEventRelayHandler.cs:153`) | EventStoreDB event UUID |
| `event-type` | Integration event CLR FullName | Domain event CLR FullName |
| `x-stream-id`, `x-stream-revision` | — | Stream ID and the event number in the stream |

The producer is a singleton Aspire `AddKafkaProducer<string,string>("event-bus")` with `Acks.All` and
`EnableIdempotence=true` (`Apis/Catalog/nShop.Catalog.Api/Bootstrapping/RegisterServicesExtensions.cs:35-39`).

## Guarantees and failure behavior

- **At-least-once.** Ack happens only after Kafka confirms delivery. A crash between produce and ack causes the event to
  be redelivered and produced again. Producer idempotence does not deduplicate across sessions
  (this is stated in the ops doc).
- **Ordering:** the Kafka key is the stream ID, so each aggregate maps to a single partition. Reordering is still possible
  through `Nack(Retry)` (KL-17).
- **Poison events** are parked. Recovery and replay procedures are covered in
  [CATALOG-RELAY-OPERATIONS.md](../../../../Apis/Catalog/CATALOG-RELAY-OPERATIONS.md).
- **Connection drop:** the worker reconnects after `ReconnectDelaySeconds` (2). The two workers are independent.

## Configuration

| Key | Default | Required |
| --- | --- | --- |
| `Catalog:EventRelay:IntegrationStartFrom` / `ProjectionStartFrom` | none | **Yes.** Startup fails without it. The AppHost sets `Start` (`nShop.AppHost/AppHost.cs:30-33`). |
| `Catalog:EventRelay:IntegrationGroupName` / `ProjectionGroupName` | `catalog-integration` / `catalog-projection` | The two values must be distinct |
| `Catalog:EventRelay:IntegrationTopic` / `ProjectionTopic` | `catalog` / `catalog-projection` | — |
| `Catalog:EventRelay:MaxRetryCount`, `MessageTimeoutSeconds`, `BufferSize`, `CheckPoint*`, `ReconnectDelaySeconds` | 10, 30, 10, 1/1/10, 2 | — |
| `ConnectionStrings:eventstore` | — | Yes |

## Tests

| File | Covers | Docker |
| --- | --- | --- |
| `Tests/nShop.Catalog.IntegrationTests/Relay/CatalogEventRelayTests.cs` | Every row of the decision table for both handlers (fake context and producer) | no |
| `Tests/nShop.Catalog.IntegrationTests/Relay/EventRelayOptionsTests.cs` | Start-position parsing and options validation | no |
| `Tests/nShop.Catalog.IntegrationTests/Relay/PersistentSubscriptionRelayIntegrationTests.cs` | Idempotent group creation and relay from a real KurrentDB | yes |

**Gaps:** no tests cover reordering under `Nack(Retry)`, behavior after `MaxRetryCount`, or relay + SyncService end to end.

## Known limitations

KL-05, KL-09, KL-17, KL-39 (timeout mismatch parks valid events during Kafka outages). The integration topic has no consumer (KL-27).

Additional Phase 3 facts:
- Both groups read **all** of `$all` because there is no server-side filter.
- The integration `EventId` is overwritten by reflection on `<EventId>k__BackingField` (`Publishing/IntegrationEventRelayHandler.cs:16`).
- The real-server test uses KurrentDB 25.1, but the AppHost uses EventStoreDB 23.10.1.

Non-Docker relay tests: 42/42 passed on 2026-12-14. Deep dive: [learning Topic 02](../../learning/02-reliable-event-relay.md).
