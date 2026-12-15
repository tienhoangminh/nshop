# Messaging Map

> Topic: Every message channel, its producers and consumers, and its contract · Last verified: 2026-12-14 (Batch 1 evidence clarification 2026-12-15) · Status: Verified for source review and recorded 2026-12-14 non-Docker/harness evidence; real brokers/EventStoreDB were not exercised in that session, and Batch 1 did not rerun tests
> Related: [catalog-relay](./services/catalog-relay.md), [catalog-projection](./services/catalog-projection.md), [inventory](./services/inventory.md#outbox-publishing)

## Channels

| Channel | Producer (location) | Consumer (location) | Key | Value | Headers | Producer config |
| --- | --- | --- | --- | --- | --- | --- |
| EventStoreDB streams `<aggregate-guid>` | `EventStoreDBRepository.AddAsync/UpdateAsync` (`Infrastructure/EventStore/nShop.Infrastructure.EventStore.EventStoreDB/EventStoreDBRepository.cs:72-111`) | Relay persistent subscriptions on `$all` | — | Domain event JSON; event type = CLR FullName | — | `NoStream` / expected revision |
| Kafka `catalog` | `IntegrationEventRelayHandler` (`Apis/Catalog/nShop.Catalog.Api/Publishing/`) **and** `SystemStartedIntegrationEvent` through `KafkaEventBus` (`Bootstrapping/SystemEventsExtensions.cs`) | **None in repo** (KL-27) | Relay: stream ID. System event: type FullName | Integration event JSON | Relay: `x-event-id`, `event-type`. System event: none | Aspire producer, `acks=all`, idempotent |
| Kafka `catalog-projection` | `ProjectionEventRelayHandler` | `nShop.Catalog.SyncService` group `catalog-api-consumer` | Stream ID | Raw domain-event JSON | `x-event-id`, `x-stream-id`, `x-stream-revision`, `event-type` | same |
| Kafka `catalog-projection-dlq` | `KafkaPullServiceWorker.PublishToDlqAsync` (`Infrastructure/nShop.Infrastructure.KafkaPullService/`) | **None** (manual inspection only) | Original key | DLQ envelope JSON (web-cased) | none | Worker-owned producer, `acks=all`, idempotent |
| Kafka `inventory.events` (`Inventory:Kafka:Topic`) | `OutboxPublisher` → `KafkaEventBus` (`Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/`) | **None in repo** | Event type FullName, so there is no per-entity ordering and at most 4 keys (KL-21) | Integration event JSON | none | Bare `ProducerConfig`, which inherits librdkafka 2.15.0 defaults: `acks=all`, no idempotence, 300 s timeout (KL-21, KL-24) |
| Unused: `IProjectionBus` → `catalog-projection` | `KafkaProjectionBus` (registered, never injected) | — | Type FullName | Domain JSON | none | fire-and-forget `Produce` (KL-10) |

## Contracts

| Contract set | Location | Serialization |
| --- | --- | --- |
| Catalog domain events | `Apis/Catalog/nShop.Catalog.Abstractions/DomainEvents/` | `System.Text.Json` defaults (PascalCase, case-sensitive) |
| Catalog integration events | `Apis/Catalog/nShop.Catalog.Abstractions/IntegrationEvents/`. AutoMapper profile `Apis/Catalog/nShop.Catalog.Api/AutoMapperProfiles/Aggregate2IntegrationEventProfile.cs` | same |
| Inventory integration events | `Apis/Inventory/nShop.Inventory.Application/IntegrationEvents/` (Reserved, ReservationReleased, ReservationFulfilled, Received) | same; publish-side whitelist in `InventoryIntegrationEventDeserializer.cs` |
| Base types | `nShop.Core/IntegrationEvent/` (`IIntegrationEvent.EventId`, `IntegrationEvent` with a v7-style `EventId` and `Timestamp`) | — |

**Schema evolution:** there is no schema registry and no version field. A rename breaks both persisted EventStoreDB history
and in-flight Kafka messages (KL-05). Adding a property is tolerated by the default `System.Text.Json` behavior
(this is standard library behavior, not a repo mechanism).

## Delivery guarantees

| Hop | Guarantee | Duplicate handling downstream |
| --- | --- | --- |
| Command → EventStoreDB | Atomic per append, with optimistic concurrency | n/a |
| EventStoreDB → Kafka (relay) | At-least-once; per-key ordering only while no `Nack(Retry)` happens (KL-17) | `x-event-id` = EventStoreDB UUID is stable across redeliveries |
| Kafka → SyncService | At-least-once; commit after all handlers succeed or the DLQ write is confirmed | Only root creation is idempotent (KL-13, KL-15) |
| Inventory DB → outbox → Kafka | At-least-once; `MessageId` = `EventId` is stable | Consumers must deduplicate (none exist) |

**Verification note:** current channel/contract behavior is source-observed; 2026-12-14 Phase 3 recorded non-Docker
and in-process harness evidence, not real Kafka/EventStoreDB/MongoDB/Elasticsearch/Redis execution. Latest accepted A4
closure evidence (2026-12-15, commit `503bd05`: Inventory UnitTests 184/184, IntegrationTests 162/162 including
Docker/Testcontainers) is recorded separately and was not rerun by Batch 1.
