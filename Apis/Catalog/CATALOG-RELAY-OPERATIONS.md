# Catalog Event Relay Operations

The Catalog API creates two independent EventStoreDB persistent subscriptions to
`$all`: `catalog-integration` and `catalog-projection`. Configure the initial
position separately for each group:

```text
Catalog:EventRelay:IntegrationStartFrom
Catalog:EventRelay:ProjectionStartFrom
```

Both settings are required at startup. Valid values are `Start`, `End`, or an
unsigned EventStoreDB `commit:prepare` position. The local Aspire configuration
explicitly uses `Start` for both groups. Deployments must make an intentional
choice for each group; there is no universally safe default.

## Deployment and recovery

- **First deployment:** choose the starting point independently for each group
  before starting Catalog. `Start` replays matching historical events from
  `$all`; it can republish old integration events and cause downstream side
  effects. Consumers must not be assumed to treat replay as harmless. `End`
  excludes history before the new subscription is created, so earlier events
  may never be relayed. A commit/prepare position supports an explicitly
  coordinated cutover.
- **Normal restart:** keep the same group names. EventStoreDB retains each
  group's checkpoint; startup reuses it and does not reset or update its
  settings. Changing configured options for an existing group is reported as
  configuration drift, but the persisted settings and checkpoint remain in
  force.
- **Intentional replay:** plan for duplicate historical publications and
  downstream side effects. Quiesce or coordinate consumers as needed, preserve
  the old group for investigation, and create a separately named group with an
  explicitly chosen position when a parallel replay is needed.
- **Delete and recreate:** deleting a group discards its checkpoint. The new
  group starts from its configured initial position, potentially replaying
  history (`Start`) or skipping it (`End`/later position). Do not delete a group
  as a routine restart or recovery action.
- **Broken deployment:** retain the group and checkpoint while diagnosing
  relay/Kafka failures. Correct application/configuration issues and restart
  the same group. Review parked events and delivery state before any deliberate
  replay; changing a start-position setting does not move an existing group's
  checkpoint.

The relay queries `$all` subscription info on an existing-group response and
logs settings drift and the last checkpoint when the server exposes that API.
If the server does not expose subscription settings, it warns that drift could
not be checked. It never automatically updates or recreates an existing group.

## Event ownership and unsupported events

Catalog aggregate streams use GUID stream IDs, and the repository appends events
without custom metadata. Catalog ownership is therefore identified using the
existing persisted event-type convention: full CLR names in the
`nShop.Catalog.DomainEvents` namespace. The relay ACKs system events and events
outside that namespace. An unknown event type within the Catalog namespace, a
Catalog type that does not implement `ICatalogEvent`, or a Catalog event with
invalid JSON is parked rather than silently discarded. The integration relay
also explicitly excludes its existing non-integration Catalog event types.

An event with an empty type name is parked as unclassifiable malformed
metadata. A non-empty malformed type name outside the Catalog namespace still
has no reliable ownership marker and cannot be distinguished from an unrelated
`$all` event. Future Catalog events must retain the Catalog namespace
convention. Introducing a separate ownership marker would require a compatible
write/read transition for existing EventStoreDB history; do not assume legacy
events have such metadata.

## Kafka producer durability

The Catalog producer enables idempotence and `acks=all`; `ProduceAsync` must
complete successfully before the EventStoreDB event is ACKed. Idempotence
prevents duplicates from Kafka producer retries within a producer session, but
it does not deduplicate a second relay attempt after an EventStoreDB redelivery
or process restart. Delivery remains at-least-once, not exactly-once.

`acks=all` waits for the current in-sync replica set. It does not by itself
guarantee replicated durability: production broker/topic configuration must
provide an appropriate replication factor and `min.insync.replicas`. The local
Aspire broker is for development and does not demonstrate multi-replica
durability. Verify the deployed broker and topic settings independently.
