---
applyTo: "Apis/Catalog/**,Infrastructure/EventStore/**,Infrastructure/nShop.Infrastructure.KafkaPullService/**,Infrastructure/nShop.Infrastructure.EventBus.Kafka/**,nShop.Core/**"
---

# Catalog-specific guidance

- Before you edit anything, read the relevant knowledge-base document. Write side: `docs/knowledge-base/ai/services/catalog-write.md`.
  Relay (`Publishing/`): `services/catalog-relay.md`. SyncService and read models: `services/catalog-projection.md`.
- Command handlers must only append to EventStoreDB through `IEventRepository`. They must never publish to Kafka
  directly; the relay publishes from the event store.
- When you add a domain event, update all of the following:
  - the relay's integration mapping **or** its `IsIntentionallyNotPublished` list (`IntegrationEventRelayHandler.cs`);
  - `Product`/`Category.Project`;
  - the MongoDB, Elasticsearch, and Redis projection handlers.
  Then add a test that projects the event (not just its creation).
- Projection writes must tolerate redelivery and out-of-order delivery (known limitations KL-13 and KL-15).
- Map handler failures to meaningful `ResultStatus` values. See KL-02 for the current inconsistencies; do not copy them.
