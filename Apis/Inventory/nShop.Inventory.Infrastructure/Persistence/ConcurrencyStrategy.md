# Inventory reservation concurrency

Inventory balance mutations use PostgreSQL pessimistic locking inside one
explicit transaction. `SELECT ... FOR UPDATE` locks the stock balance row
before checking availability or changing its quantities. Competing reservations
for the same tenant, warehouse, and variant therefore observe the preceding
committed reservation before calculating availability. A transaction-scoped
advisory lock for the tenant/warehouse/variant key is acquired first, because a
row lock cannot serialize creation when the balance row does not yet exist.
Receipts, adjustments, returns, reservations, fulfillment, and transfers all
use this lock.

Reservation request IDs use a transaction-scoped PostgreSQL advisory lock, keyed
by tenant and request ID. This serializes retries even when they target different
balance rows, allowing the handler to return the committed reservation for an
identical payload or report an idempotency conflict for a different payload.
The unique `(tenant_id, reservation_request_id)` index remains the database
integrity backstop.

Release and fulfillment lock the reservation row first, then its balance row.
They update both records—and the fulfillment movement—in the same transaction.
Early business outcomes leave the transaction uncommitted, so disposing it
rolls back without partial state changes. No optimistic concurrency token or
application retry loop is layered onto these reservation locks.

Transfers acquire both balance advisory locks in deterministic warehouse-ID
order, then update the source, destination, and paired movements within one
transaction. This prevents opposite-direction transfers from deadlocking and
avoids any distributed transaction.

## Transactional outbox delivery

The receive and reservation lifecycle handlers insert integration events into
`outbox_messages` using the same scoped `InventoryDbContext` and PostgreSQL
transaction as their stock updates. The API-hosted publisher claims due rows
with `FOR UPDATE SKIP LOCKED`, persists a short lease, then publishes outside
the database transaction. Successful publications are marked afterward;
failures record an attempt, error, and exponential retry time. Expired leases
make messages available again after a process interruption.

Delivery is at least once, not exactly once. If Kafka accepts a message and the
publisher stops before persisting `published_at`, that message can be sent
again. Every event retains a stable `EventId`; consumers should deduplicate by
that ID or make handling idempotent. Inventory does not guarantee consumer-side
deduplication.
