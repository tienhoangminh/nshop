# Topic 05: Transactional Outbox, Concurrency Control, and Idempotency in Inventory

> **Topic:** Reliable event publishing from a relational write model · **Difficulty:** Advanced (§2.6 ordering and §10 lease analysis are Expert) · **Estimated study time:** 5–7 hours including exercises
> **Components:** `nShop.Inventory.Application/Handlers`, `nShop.Inventory.Infrastructure/Persistence`, `nShop.Inventory.Infrastructure/Publishing`, `nShop.Infrastructure.EventBus.Kafka`
> **Last verified:** 2026-12-14 (Batch 1 status/prerequisite clarification 2026-12-15) · **Status:** Verified for source review, recorded unit tests, and the in-process Kafka/serialization harness in the 2026-12-14 Phase 3 session. **PostgreSQL locking and lease behavior was NOT executed in that session:** Docker/Testcontainers tests were inspected but not run. A later accepted A4 closure record (2026-12-15, commit `503bd05`) reports Inventory IntegrationTests 162/162 including Docker/Testcontainers; that record was not rerun by Batch 1 and does not individually verify every item here. This is not learner mastery or production readiness.
> **Related:** [AI: inventory](../ai/services/inventory.md) · [AI: known-limitations](../ai/known-limitations.md) · [ConcurrencyStrategy.md](../../../Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/ConcurrencyStrategy.md) (the authors' design note) · [Topic 01](./01-projection-idempotency-ordering-consistency.md) · [Topic 06](./06-concurrency-control.md) (concurrency across all stores) · [Topic 07](./07-idempotent-apis.md) (retry safety of every RPC) · [Learning index](./README.md)
>
> **Scope note.** This topic is the in-depth home for the Inventory **outbox, publisher, leases, fencing, quarantine,
> and event ordering**, and also for the Inventory **lock hierarchy** (§2.4) and **idempotency mechanisms** (§2.5):
> Topics 06 and 07 summarize those two sections and link here instead of repeating them.

## Evidence labels

The labels are the same as in Topic 01. Two of them have a specific meaning here:

- **Test-asserted (Docker, not run).** A repository integration test asserts the behavior against a real PostgreSQL
  16 container (`Tests/nShop.Inventory.IntegrationTests/PostgreSqlFixture.cs`). The test was read, but Docker was
  unavailable, so it did **not** run in this session. Treat these items as strong but unexecuted evidence.
- **Runtime-confirmed (Ox).** The item was reproduced by the harness in
  [`tools/verification/topic-05-outbox`](../tools/verification/topic-05-outbox/Program.cs), which ran 7/7 confirmed.
  The harness exercises only the Kafka bus and the serialization boundary. It deliberately **does not simulate
  PostgreSQL**, because a fake cannot provide real lock semantics. It also uses a **fake `IProducer`**, so it proves
  what `KafkaEventBus` and the deserializer do, not what a real broker or the real Confluent producer does.

Evidence semantics: Runtime-confirmed = in-process harness with documented fakes (never an integration test);
Observed = source-read; External = vendor documented; Inference = reasoned but not demonstrated. **In the recorded
2026-12-14 Phase 3 session, no PostgreSQL behavior in this topic was runtime-executed:** it was Vendor Documented,
Statically Verified, or Test-asserted (Docker, not run). The later accepted A4 closure record (2026-12-15, commit
`503bd05`, Inventory IntegrationTests 162/162 including Docker/Testcontainers) is separate historical/later evidence,
not a rerun by Batch 1.

Unit tests in the recorded 2026-12-14 session: `nShop.Inventory.UnitTests`, 58/58 passed (historical snapshot; the
latest accepted A4 closure record reports 184/184).

---

## 1. Learning objectives

1. State the **dual-write problem** precisely, and show how this repository's outbox removes it for four event types.
2. Identify the **atomicity boundary** of each Inventory command, and what is inside and outside it.
3. Explain why a correct outbox still yields **at-least-once** delivery. Enumerate this publisher's duplicate windows.
4. Reason about **leases as fencing tokens**: what they protect, and what they cannot protect.
5. Analyze a **lock hierarchy** (advisory → row) for correctness (no lost updates, no oversell) and deadlock-freedom.
6. Distinguish **idempotency-key deduplication**, **natural (state-machine) idempotency**, and **consumer-side
   deduplication**, and know which this repository provides where.
7. Derive the actual **ordering guarantees** end to end, from PostgreSQL commit order to the Kafka partition, and
   explain where they break.
8. Compare a **polling publisher**, **CDC (Debezium)**, **direct publishing**, and **Kafka transactions** on
   correctness, operations, and cost, without defaulting to "more modern".
9. Contrast Inventory's outbox with Catalog's **event-store relay** (Topic 01). They solve the same problem with
   different sources of truth.

**Mandatory prerequisites:** SQL transactions; basic PostgreSQL locking; Kafka producer basics; [Topic 01 §2.2–2.4](./01-projection-idempotency-ordering-consistency.md#22-delivery-semantics) (delivery semantics and ordering).

**Recommended background:** Topic 06 concurrency control (locks/isolation) and basic outbox/CDC concepts; the SQL,
PostgreSQL, and Kafka producer fundamentals are external prerequisites, not taught in full by this topic.

---

## 2. Fundamental concepts (tied to the repository)

### 2.1 The dual-write problem

A command must (a) change state in PostgreSQL and (b) tell other systems about it through Kafka. These are two
independent resources, and no shared transaction spans them. With a naive implementation:

| Order | Crash between the two writes | Result |
| --- | --- | --- |
| Commit DB, then publish | after the commit | The state changed, but **the event is lost forever** |
| Publish, then commit DB | after the publish | **A phantom event** for a change that rolled back |
| Publish inside the open DB transaction | the commit fails after the publish | The same phantom event |

**The transactional outbox** writes the event as a **row in the same database transaction** as the state change. A
separate process then publishes the committed rows. This reduces two atomic resources to one (PostgreSQL), plus a
retriable copy step.

In nShop, four handlers do this (Observed):
- `ReserveStockCommandHandler.cs:80-90`
- `ReleaseStockReservationCommandHandler.cs:60-70`
- `FulfillStockReservationCommandHandler.cs:62-72`
- `ReceiveStockCommandHandler.cs:84-101`

All of these files are in `Apis/Inventory/nShop.Inventory.Application/Handlers/`. In each one,
`outbox.AddAsync(...)` happens before the single `SaveChangesAsync` and `CommitAsync`. For `ReserveStock` the
boundary is: `BeginTransactionAsync` at `ReserveStockCommandHandler.cs:37`, all locks and reads at `:38-68`, the
staged balance, reservation, and outbox changes at `:78-88`, then `SaveAsync` (`:89`, one EF `SaveChangesAsync`
that flushes every staged INSERT/UPDATE) and `CommitAsync` (`:90`). Every early `return` before `:90` disposes the
transaction without committing (`await using`, `:37`), which rolls back.
`OutboxMessageRepository.AddAsync` only stages an entity in the **same scoped `InventoryDbContext`**
(`Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Repositories/OutboxMessageRepository.cs:10-11`). The
DbContext is scoped per gRPC request, and so is the unit of work (`Apis/Inventory/nShop.Inventory.Infrastructure/DependencyInjection.cs:25-34`).

Test-asserted (Docker, not run): `ReceiveStock_RollsBackBusinessChangesWhenOutboxInsertFails`
(`Tests/nShop.Inventory.IntegrationTests/OutboxPublisherTests.cs:23`). A trigger makes the outbox insert fail. The
test then asserts that the balance, the movement, and the outbox row are all absent.

### 2.2 What "atomic" covers, and what it does not

```mermaid
flowchart LR
  subgraph TX["One PostgreSQL transaction (READ COMMITTED, server default)"]
    L1[advisory xact locks] --> R[SELECT ... FOR UPDATE]
    R --> S["one SaveChangesAsync flushes all staged writes (EF chooses statement order)"]
    S --> W1[UPDATE / INSERT stock_balances]
    S --> W2[INSERT stock_reservations / stock_movements]
    S --> W3["INSERT inventory_operation_requests (keyed ops only: Receive, Adjust, Return, Transfer)"]
    S --> W4["INSERT outbox_messages (Receive, Reserve, Release, Fulfill only)"]
  end
  TX -->|COMMIT| C[(committed)]
  C -.->|later, separate transactions| P[OutboxPublisher] -->|ProduceAsync| K{{Kafka inventory.events}}
```

- **Inside the boundary:** the balance, the reservation or movement, the idempotency record (keyed operations), and
  the outbox row (event-emitting operations, KL-23). They commit together or not at all.
- **Outside the boundary:** the Kafka write, and the client's receipt of the gRPC response. A commit followed by a lost
  response is the client-side counterpart of the dual-write problem. It is solved by **idempotency keys** (§2.5).
- **Isolation level:** `Database.BeginTransactionAsync()` is called without a level
  (`Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/InventoryDbContext.cs:72-77`), so the PostgreSQL
  server default applies. That default is READ COMMITTED unless the server is reconfigured (Vendor Documented:
  PostgreSQL 16 docs, §13.2.1). Correctness
  therefore relies on **explicit locks**, not on isolation-level guarantees (§2.4).

### 2.3 Polling publisher and leases

The publisher is a `BackgroundService` inside the API process
(`Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/OutboxPublisherBackgroundService.cs:14-39`). Each
iteration does the following:

1. **Claim (short transaction).**

   ```sql
   SELECT * FROM outbox_messages
   WHERE published_at IS NULL AND dead_lettered_at IS NULL
     AND (next_attempt_at IS NULL OR next_attempt_at <= @now)
     AND (lease_until IS NULL OR lease_until <= @now)
   ORDER BY created_at LIMIT 1 FOR UPDATE SKIP LOCKED
   ```

   The claim then sets `lease_id` (a fresh random GUID per `PublishBatchAsync` call) and `lease_until = now + 1 min`
   and **commits** (`OutboxMessageRepository.cs:13-46`; `OutboxPublisher.cs:15-28`). `@now` is
   `DateTimeOffset.UtcNow` of the **app host**, passed in as a parameter, not the database's `now()` (`OutboxPublisher.cs:27`).
2. **Publish outside any DB transaction.** The publisher calls `IEventBus.PublishAsync`, which returns the task from
   Confluent's `ProduceAsync` (`OutboxPublisher.cs:63-66`; `KafkaEventBus.cs:15-21`). That task completes with the
   broker's delivery report or faults with a `ProduceException` (Vendor Documented: Confluent.Kafka
   `IProducer.ProduceAsync` XML docs). The harness confirms only the pass-through: with a fake producer,
   `PublishAsync` stays pending until the producer task completes, and an async failure propagates
   (Runtime-confirmed O2a/O2b, fake producer).
3. **Acknowledge with a fence.** `UPDATE ... SET published_at = now, lease_id = NULL, lease_until = NULL,
   next_attempt_at = NULL, last_error = NULL WHERE message_id = @id AND lease_id = @lease AND published_at IS NULL`
   (`OutboxMessageRepository.cs:49-68`). On failure, the same fenced predicate guards an update that increments
   `attempt_count`, records the error, clears the lease, and sets either `next_attempt_at` or `dead_lettered_at`
   (`:70-96`). Both are single auto-committed `ExecuteUpdateAsync` statements; a `false` return (0 rows) means the
   lease was lost, and the publisher only logs a warning (`OutboxPublisher.cs:86-92`, `:115-121`).

Why claim-then-publish, instead of holding `FOR UPDATE` during the publish?

- Holding a row lock (and a DB connection and transaction) for the length of a network call to Kafka would hold
  connections, block vacuum on the row, and turn Kafka latency into database contention.
- The **lease** replaces the long lock with a timestamp. **`SKIP LOCKED`** keeps concurrent claimers from blocking each
  other while each claim transaction is in flight.

**Why two claimers cannot both win the same row (Vendor Documented, PostgreSQL 16 §13.2.1 and `SELECT` locking
clause).** Claimer B's statement snapshot may predate claimer A's claim commit, so B can *find* a row that A has just
leased. Two rules then protect it:

- If A's claim transaction is still open, the row is locked and `SKIP LOCKED` skips it immediately.
- If A has already committed, B locks the row and READ COMMITTED **re-evaluates the `WHERE` clause against the updated
  row version** before returning it. A's committed `lease_until` is now in the future, so the
  `lease_until IS NULL OR lease_until <= @now` predicate fails and B drops the row.

So exclusivity rests on the lease predicate plus PostgreSQL's re-check, not on the row lock alone (the row lock lasts
only for the claim transaction). This is Vendor Documented reasoning applied to the code; it was not executed here.

Test-asserted (Docker, not run): `ConcurrentPublishersClaimDifferentActiveLeases` (`OutboxPublisherTests.cs:299`).
Two concurrent claims over 12 rows get 6 each, with no overlap.

**The lease as a fencing token.** The `lease_id` predicate on the acknowledgement means that a publisher whose lease
was taken over cannot overwrite the new owner's outcome. Strictly, `lease_id` is an **ownership token compared for
equality** (a compare-and-set on the row), not Kleppmann's monotonically increasing fencing token. That is sufficient
here because the only protected resource is the same row that stores the token. Test-asserted (Docker, not run):
- `ReclaimedLeaseFencesOldFailureWriter` (`:327`)
- `ExpiredLeaseCanBeReclaimedWhilePublisherIsProcessingAndFencesOldPublisher` (`:672`)

The fence protects the **database record**. It cannot un-send the Kafka message the old owner already produced, and
that is the root of the duplicate windows in §2.7.

### 2.4 Concurrency control: the lock hierarchy

Pessimistic control is used throughout. There is no row version and no optimistic retry loop
(`Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/ConcurrencyStrategy.md:3-29`).

| Level | Lock | Key | Where | Purpose |
| --- | --- | --- | --- | --- |
| L1 | `pg_advisory_xact_lock(hashtext(tenant), hashtext(op || ':' || key))` | idempotency key per operation type | `Persistence/Repositories/InventoryOperationRequestRepository.cs:9-19` | Serialize retries of the same request, so the second one sees the first one's record |
| L1′ | `pg_advisory_xact_lock(hashtext(tenant), hashtext(requestId))` | reservation request ID | `Persistence/Repositories/StockReservationRepository.cs:40-48` | Same, for reservations |
| L2 | `SELECT ... FROM stock_reservations ... FOR UPDATE` | reservation row | `StockReservationRepository.cs:17-28` | Release and fulfill of one reservation are mutually exclusive |
| L3 | `pg_advisory_xact_lock(hashtext(tenant), hashtext(wh || ':' || variant))` | balance identity | `Persistence/Repositories/StockBalanceRepository.cs:9-18` | Serialize work on a balance **even before the row exists** (Receive and Transfer create balances) |
| L4 | `SELECT ... FROM stock_balances ... FOR UPDATE` | balance row | `StockBalanceRepository.cs:32-45` | Read the latest committed quantities, and hold them until commit |

`_xact_` advisory locks are released automatically at commit or rollback (Vendor Documented: PostgreSQL 16 §13.3.5),
so an early `return` that disposes the transaction releases everything. Lock waits are unbounded (no `lock_timeout`),
and no row-version token backs these locks; [Topic 06 §2.4–2.5](./06-concurrency-control.md#24-pessimistic-in-inventory-duration-contention-timeouts)
covers both, so they are not repeated here.

**Why L3 exists when L4 already locks the row.** `FOR UPDATE` cannot lock a row that does not exist yet. Two
concurrent `ReceiveStock` calls for a new (warehouse, variant) would both see "no row" and both try to insert. The
composite primary key would then reject one of them with an *error*, not a wait. L3 serializes the two creators.

**Why reading after the lock is correct under READ COMMITTED.** Each statement takes a fresh snapshot. The
`SELECT ... FOR UPDATE` runs **after** L3 is acquired, so it sees everything the previous lock holder committed
(Vendor Documented: PostgreSQL 16 §13.2.1). Under REPEATABLE READ, the snapshot would date from the first statement of
the transaction (here, the first advisory-lock `SELECT`, which runs *before* the wait). The design would then need
different reasoning, or would hit serialization errors (Exercise 4).

**Why L2 needs no advisory lock in front of it.** Release and Fulfill lock the reservation row directly. If a
concurrent Fulfill holds that row, the Release's `FOR UPDATE` waits; when Fulfill commits, PostgreSQL re-checks the
`WHERE` clause and **returns the updated row version** (Vendor Documented, same section). The Release therefore sees
`Status = Fulfilled` and returns `InvalidReservationState` (`ReleaseStockReservationCommandHandler.cs:29-38`). The
row already exists, so the "lock what does not exist yet" problem that motivates L3 does not arise.

**Deadlock-freedom (Inference from lock-order analysis; one case is Test-asserted).** Every handler acquires locks in
a consistent partial order:

```text
L1/L1′ (request or idempotency key)  →  L2 (reservation row)  →  L3 (balance key; two keys sorted by warehouse GUID)  →  L4 (balance rows)
```

- Release and Fulfill take L2 then L3. Every other handler skips L2.
- Transfer sorts its two L3 keys by warehouse GUID (`Handlers/TransferStockCommandHandler.cs:68-75`). Its two L4 row
  locks are then taken in source → destination order, **unsorted** (`:77-96`). That is safe only because any other
  transaction touching either balance must first pass the same L3 key, so it cannot already hold one of those rows.
  L3 ordering, not L4 ordering, is what prevents the opposing-transfer deadlock.
- No handler acquires a lower level after a higher one, so the classic wait-for cycle cannot form.
- Test-asserted (Docker, not run): `OpposingConcurrentTransfersCompleteWithoutDeadlockAndRemainIdempotent`
  (`Tests/nShop.Inventory.IntegrationTests/StockReservationWorkflowTests.cs:355`).
- Residual theoretical risk: `hashtext` is a 32-bit hash, and all advisory keys share one namespace. A collision
  between, say, a request key and a balance key of the same tenant only adds serialization. A *cycle* would need two
  coordinated collisions, which is negligible but nonzero (Inference).

**Oversell prevention.** `ReserveStock` checks `Quantity > balance.AvailableQuantity` while it holds L3 and L4
(`Handlers/ReserveStockCommandHandler.cs:54-68`). Database CHECK constraints (reserved ≤ on-hand, both ≥ 0) are the
backstop (`Persistence/Configurations/StockBalanceConfiguration.cs`). Test-asserted (Docker, not run):
`ConcurrentReservationsCannotOversellAvailableStock` (`StockReservationWorkflowTests.cs:53`).

### 2.5 Idempotency: three different mechanisms

| Mechanism | Used by | How it works | Retry response |
| --- | --- | --- | --- |
| **Idempotency key + payload fingerprint + stored result** | Receive, Adjust, Return, Transfer | L1 lock → look up `(tenant, op, key)` → if found: same SHA-256 fingerprint ⇒ return the **stored result snapshot**; a different fingerprint ⇒ `IdempotencyConflict` (gRPC `AlreadyExists`). Otherwise do the work and insert the record **in the same transaction** (`Handlers/ReceiveStockCommandHandler.cs:38-101`; `Application/OperationRequestFingerprint.cs:15-56`) | Identical to the original response (replay-stable) |
| **Natural key** (the request ID is stored on the entity) | Reserve | L1′ lock → look up the reservation by `(tenant, reservationRequestId)` → if it exists and matches warehouse, variant, and quantity ⇒ return it; else a conflict. A unique index is the backstop (`Handlers/ReserveStockCommandHandler.cs:37-52`; `ux_stock_reservations_tenant_request`) | The current reservation (it may since have been released) |
| **State-machine guard** | Release, Fulfill | Reservation row locked (L2) → if the status is not `Reserved` ⇒ `InvalidReservationState` (`Handlers/ReleaseStockReservationCommandHandler.cs:29-38`) | **Not replay-stable:** a retry after success returns `FailedPrecondition` (KL-22) |

Important properties (Observed):

- A **deduplicated retry never writes an outbox row**. The replay path returns before any `AddAsync` and never commits.
  So a client retry that **reuses the same idempotency key or reservation request ID** cannot create a duplicate
  event, and a Release/Fulfill retry is rejected by the state guard before any outbox write. This holds only for
  retries in that sense: a client that generates a new key per attempt gets a second effect *and* a second event, and
  the guarantee lasts only as long as the idempotency record does (today forever; KL-37). Within those terms,
  duplicates can only arise in the publisher (§2.7).
- The idempotency record and the business change commit atomically. A failure leaves neither behind, so a retry can
  succeed. Test-asserted (Docker, not run): `ReceiveStock_MovementFailureRollsBackOperationRecordAndRetryCanSucceed`
  (`Tests/nShop.Inventory.IntegrationTests/StockOperationTests.cs:113`).
- Concurrent duplicate requests: `ReceiveStock_ConcurrentIdenticalRequestsCommitOnceAndReturnSameResult` (`:65`) and
  `ConcurrentRetriesWithSameRequestIdCreateOneReservation` (`StockReservationWorkflowTests.cs:249`).
  Test-asserted (Docker, not run).
- The fingerprint is canonical (length-prefixed fields, `G29` decimals), so `5` and `5.000` deduplicate. Unit-tested
  and **run**: `OperationRequestFingerprintTests` (part of 58/58).
- For effect- vs response-idempotency across **all** RPCs, including Catalog's non-idempotent creates (KL-43), see
  [Topic 07](./07-idempotent-apis.md). This section remains the detailed reference for the Inventory mechanisms.

### 2.6 Ordering, end to end

| Stage | Order guarantee | Evidence |
| --- | --- | --- |
| PostgreSQL, per balance | **Total.** All mutations of one `(tenant, wh, variant)` are serialized by L3. The event's `Timestamp` (later `created_at`) is taken **after** the lock (`StockReservedIntegrationEvent.Create` is called after L3/L4), so on one host the commit order matches the `created_at` order. | Observed |
| PostgreSQL, across balances | None needed | — |
| Clock | `created_at` = `DateTime.UtcNow` of the API host. Wall clocks can step backwards (NTP), and hosts can be skewed against each other. | Observed: `Persistence/OutboxMessage.cs:40`; Inference about clocks |
| Claim | `ORDER BY created_at LIMIT 1`, one message at a time, on one host with no failures ⇒ publication follows `created_at` order | Observed: `OutboxMessageRepository.cs:27-37`; `OutboxPublisher.cs:17` |
| Claim with a failure | The failed message gets `next_attempt_at` in the future and is **skipped**. Later messages for the same balance or reservation are published **before** it. | Observed: the claim predicate |
| Claim with N publishers (N API replicas) | `SKIP LOCKED` lets publisher B take message k+1 while A is still publishing k | Observed; Inference about the resulting order |
| Kafka partitioning | **Key = event CLR type name.** All `StockReserved` events share a partition, all `StockReservationReleased` events share another, and so on. The three events of **one reservation have three different keys**. | Runtime-confirmed O1; `Infrastructure/nShop.Infrastructure.EventBus.Kafka/KafkaEventBus.cs:19-21` |
| Producer retries | Even within one partition, librdkafka retries without idempotence (`message.send.max.retries`=INT32_MAX, `max.in.flight`=1000000 by default) "may cause reordering" | Vendor Documented: librdkafka 2.15.0 `CONFIGURATION.md`; config unset (Runtime-confirmed O6) |
| Event payload | There is no sequence or version number (only `EventId` and `Timestamp`) | Observed: `Application/IntegrationEvents/*` |

**Net guarantee:** Inventory provides **no per-entity ordering guarantee to consumers**, and gives them no sequence
number with which to restore order. A consumer can receive `StockReservationReleased` before `StockReserved` for the
same reservation. It can detect this only through domain knowledge, for example "release for an unknown reservation".
This is KL-21 with its consequence spelled out. §8 discusses whether that is acceptable.

### 2.7 Why the outbox is still at-least-once: the duplicate windows

| # | Window | What happens | Evidence |
| --- | --- | --- | --- |
| W1 | Kafka accepted the message, then the publisher crashed before `MarkPublished` | The lease expires (1 min), the message is re-claimed and **re-published with the same `EventId`** | Test-asserted (Docker, not run): `CrashAfterKafkaAcceptsMessageCanCauseDuplicateWithStableEventId` (`OutboxPublisherTests.cs:546`) |
| W2 | `MarkPublished` itself fails (DB error) | `PublishBatchAsync` throws, and the loop waits 5 s. The lease is still held, so after it expires the message is re-published. This failure is correctly **not** counted as a Kafka failure. | Test-asserted (Docker, not run): `DatabaseAcknowledgementFailureIsNotRecordedAsKafkaFailureAndCanRedeliver` (`:592`) |
| W3 | Publishing takes longer than the lease, and another replica re-claims the message | Both publishers produce. The fence keeps one DB outcome, but Kafka holds two copies. | Test-asserted (Docker, not run): `ExpiredLeaseCanBeReclaimedWhilePublisherIsProcessingAndFencesOldPublisher` (`:672`). See §10.4 for why this is reachable with the default settings. |
| W4 | Producer-internal retry: the broker wrote the message but the ack was lost, so librdkafka resends it | A duplicate within one producer session, because `enable.idempotence` is off | Vendor Documented: librdkafka 2.15.0 defaults (`message.send.max.retries`=INT32_MAX, `enable.idempotence`=false); Runtime-confirmed O6 (config unset, librdkafka 2.15.0 loaded) |
| W5 | Shutdown cancels a publish in flight | `OperationCanceledException` is not recorded as a failure, and the lease stays. Cancelling `ProduceAsync` only stops *waiting* for the delivery report; the message may still be delivered. The message is re-claimed after the lease expires. | Observed: `OutboxPublisher.cs:67`; Vendor Documented: Confluent `IProducer.ProduceAsync` ("a cancellation token to observe whilst waiting"); Inference for the duplicate |

There is no deduplication on the publishing side, and there cannot be with this design. The **consumer** must
deduplicate by `EventId`. That ID is stable because the outbox primary key *is* the event ID, and the payload carries
it: `MessageId = EventId` (Runtime-confirmed O4; `Persistence/OutboxMessage.cs:24-42`). The authors state this
contract explicitly (`ConcurrencyStrategy.md:41-45`).

---

## 3. Problems the design solves

| Problem | Mechanism |
| --- | --- |
| Lost or phantom events (dual write) | Outbox row inserted in the business transaction |
| Oversell under concurrency | L3 + L4 locks plus CHECK constraints |
| Duplicate effects from client retries and timeouts | Idempotency keys and stored results; the natural request-ID key |
| Concurrent Release vs. Fulfill | L2 reservation row lock + state guard. Test-asserted (Docker, not run): `ConcurrentReleaseAndFulfillCommitOnlyOneLifecycleTransition` (`StockReservationWorkflowTests.cs:127`) |
| Deadlocks between opposing transfers | Deterministic L3 ordering |
| Kafka unavailability must not block sales | The outbox decouples them: commands commit, and publishing catches up later (§9.1) |
| Publisher crash | Leases expire, and other replicas or a restart pick the message up |
| Poison outbox rows | Whitelisted deserialization; immediate quarantine (`OutboxPublisher.cs:34-60`, Observed; Test-asserted (Docker, not run): `InvalidJsonOutboxPayloadIsQuarantined`, `UnsupportedOutboxEventIsQuarantinedWithoutPublishing`). Runtime-confirmed O5 covers only the exception types the deserializer throws. |
| Visibility into the outbox | The `nShop.Inventory.Outbox` meter: pending, oldest age, quarantined, success, failure, retry, and duration (`Publishing/OutboxMetrics.cs`) |

---

## 4. Repository implementation (component map)

| Concern | Component | Source |
| --- | --- | --- |
| Entry point and error mapping | `InventoryGrpcService` | `Apis/Inventory/nShop.Inventory.Api/InventoryGrpcService.cs:153-213` |
| Tenant source | `HttpInventoryTenantContext` (`tenant_id` claim) | `Apis/Inventory/nShop.Inventory.Api/Tenancy/HttpInventoryTenantContext.cs:9-23` |
| Unit of work and transaction | `InventoryDbContext : IInventoryUnitOfWork` | `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/InventoryDbContext.cs:67-77` |
| Write guards | `ValidateTrackedChanges` (tenant ownership, immutable movements) | `InventoryDbContext.cs:79-106` |
| Locks | Balance, reservation, and operation repositories | `Persistence/Repositories/*Repository.cs` |
| Idempotency | `OperationRequestFingerprint`; `inventory_operation_requests` (PK = tenant + op + key) | `Application/OperationRequestFingerprint.cs`; `Persistence/Configurations/InventoryOperationRequestRecordConfiguration.cs` |
| Outbox row | `OutboxMessage` (`MessageId`, `EventType`, `Payload`, `CreatedAt`, `PublishedAt`, `AttemptCount`, `NextAttemptAt`, `DeadLetteredAt`, `LastError`, `LeaseId`, `LeaseUntil`) | `Persistence/OutboxMessage.cs` |
| Outbox index | `ix_outbox_messages_pending (published_at, next_attempt_at, lease_until, dead_lettered_at, created_at)` | `Persistence/Configurations/OutboxMessageConfiguration.cs:15-24` |
| Publisher loop | `OutboxPublisherBackgroundService` (idle 1 s, error 5 s) | `Publishing/OutboxPublisherBackgroundService.cs:11-39` |
| Publish, retry, and quarantine | `OutboxPublisher` (batch 1, lease 1 min, max 10 attempts, backoff `min(300, 2^a)` s where `a` = attempts recorded before this failure, so 1, 2, 4, … 256 s; the 300 s cap is never reached because the 10th failure quarantines instead) | `Publishing/OutboxPublisher.cs:15-155`; backoff `:138`; quarantine decision `:72` |
| Whitelisted contract | `InventoryIntegrationEventDeserializer` (4 types) | `Publishing/InventoryIntegrationEventDeserializer.cs` |
| Kafka | `KafkaEventBus` (key = type name, no headers); bare `ProducerConfig`. The outbox uses the single-event `PublishAsync`; the batch overload, which swallows failures, is unused (KL-25; Runtime-confirmed O3, fake producer) | `Infrastructure/nShop.Infrastructure.EventBus.Kafka/KafkaEventBus.cs:15-29`, `:31-47`; `Apis/Inventory/nShop.Inventory.Infrastructure/DependencyInjection.cs:42-50` |

**A subtle fact worth knowing.** The background publisher resolves the same scoped `InventoryDbContext`, but there is
no HTTP request, so the tenant context returns `Guid.Empty`. This still works because `outbox_messages` has **no
tenant query filter** (`InventoryDbContext.cs:29-36` lists filters only for the four tenant-owned entities), and
`ValidateTrackedChanges` checks only those entities (`:91-104`). The outbox is deliberately a cross-tenant system
table (Observed).

---

## 5. Important source references (quick list)

- Business transaction and outbox insert:
  - `ReserveStockCommandHandler.cs:37-91`
  - `ReceiveStockCommandHandler.cs:38-102`
  - `ReleaseStockReservationCommandHandler.cs:28-71`
  - `FulfillStockReservationCommandHandler.cs:29-73`
- Claim SQL: `OutboxMessageRepository.cs:27-37`. Fenced acknowledgements: `:49-68`, `:70-96`.
- Quarantine of poison messages: `OutboxPublisher.cs:32-59`. Retry and quarantine after publish failures: `:67-106`.
  Backoff: `:138`.
- Metrics snapshot after **every** batch, including empty ones: `OutboxPublisher.cs:124-127`;
  `OutboxMessageRepository.cs:98-124`.
- Kafka key: `KafkaEventBus.cs:19-21`. Producer configuration: `Apis/Inventory/nShop.Inventory.Infrastructure/DependencyInjection.cs:43-47`.
- Event ID generation: `StockReservedIntegrationEvent.cs:42` (`Guid.NewGuid()`, a random v4). Compare the base class
  default, `nShop.Core/IntegrationEvent/IntegrationEvent.cs:11-15`, which uses v7.

---

## 6. Step-by-step execution flows

### 6.1 ReserveStock (command + outbox)

```mermaid
sequenceDiagram
    participant C as gRPC client
    participant G as InventoryGrpcService
    participant H as ReserveStockCommandHandler
    participant DB as PostgreSQL

    C->>G: ReserveStock(requestId, wh, variant, qty) + JWT
    G->>G: ParseGuid / ParseQuantity (InvalidArgument)
    G->>H: Send(ReserveStockCommand)
    H->>H: Validate tenant, qty, and requestId

    H->>DB: BEGIN
    H->>DB: pg_advisory_xact_lock(tenant, requestId)
    Note over H,DB: L1 - Idempotency lock

    H->>DB: SELECT reservation WHERE (tenant, requestId)

    alt Reservation already exists
        alt Same payload
            H-->>G: Return existing reservation
        else Different payload
            H-->>G: IdempotencyConflict
            Note over H,DB: Transaction disposed and rolled back
        end
    else New reservation
        H->>DB: pg_advisory_xact_lock(tenant, wh:variant)
        Note over H,DB: L3 - Stock key lock

        H->>DB: SELECT stock_balances FOR UPDATE
        Note over H,DB: L4 - Row-level lock

        H->>H: Check qty against available stock
        H->>H: balance.Reserve()
        H->>H: StockReservation.Create()

        H->>H: StockReservedIntegrationEvent.Create()
        Note over H: EventId = NewGuid, Timestamp = UtcNow

        H->>DB: UPDATE balance
        H->>DB: INSERT reservation
        H->>DB: INSERT outbox_messages

        H->>DB: COMMIT
        Note over H,DB: Advisory and row locks released

        H-->>G: Success(reservation)
    end

    G-->>C: StockReservationResponse
```

Evidence: `ReserveStockCommandHandler.cs:22-91`. Error mapping: `InventoryGrpcService.cs:188-213`.

### 6.2 Outbox publishing (happy path, failure, quarantine)

```mermaid
sequenceDiagram
    participant BG as OutboxPublisherBackgroundService
    participant P as OutboxPublisher
    participant DB as PostgreSQL
    participant B as KafkaEventBus
    participant K as Kafka

    loop Every iteration (scope per batch)
        BG->>P: PublishBatchAsync

        P->>DB: BEGIN
        P->>DB: SELECT ORDER BY created_at LIMIT 1 FOR UPDATE SKIP LOCKED
        P->>DB: SET lease_id and lease_until = now + 1 min
        P->>DB: COMMIT

        alt Poison message (unknown type or bad JSON)
            P->>DB: Fenced UPDATE dead_lettered_at = now
            Note over P,DB: Quarantine message

        else Valid message
            P->>B: PublishAsync(event)
            B->>K: ProduceAsync(key = type FullName, value = JSON)

            alt Delivery report OK
                K-->>B: Persisted
                P->>DB: Fenced UPDATE published_at = now
                P->>DB: Clear lease

                Note over P,BG: If DB update fails, exception escapes PublishBatchAsync
                Note over BG: Wait 5 seconds
                Note over P,DB: Message may be republished after lease expiration (W2)

            else ProduceException or other failure
                P->>DB: Fenced UPDATE attempt_count + 1
                P->>DB: SET next_attempt_at using exponential backoff
                Note over P,DB: Delay = 2^(attempts so far) seconds
                Note over P,DB: Quarantine at the 10th failure
            end
        end

        P->>DB: Metrics snapshot over outbox_messages

        opt No rows claimed
            BG->>BG: Wait 1 second
        end
    end
```

Evidence: `OutboxPublisherBackgroundService.cs:18-39`; `OutboxPublisher.cs:20-128`; `OutboxMessageRepository.cs`.
Runtime-confirmed with a fake producer: O2a (`KafkaEventBus.PublishAsync` completes only when the producer task
completes; that the real task completes on the broker's delivery report is Vendor Documented); O2b (an async delivery
failure propagates out of the bus; the `RecordFailure` call that follows is Observed in `OutboxPublisher.cs:67-78`, not
executed); O5 (the poison exception types).

### 6.3 Idempotent replay (ReceiveStock retried after a lost response)

1. The first call commits the balance, the movement, the outbox row, and the operation record holding a JSON
   **snapshot** of the resulting balance (`ReceiveStockCommandHandler.cs:84-101`).
2. The response is lost and the client retries with the same `IdempotencyKey`.
3. The second call takes L1, finds the record, and the fingerprints match. It returns
   `RestoreBalance(snapshot)`: the balance **as it was after the original call**, not the current balance
   (`OperationRequestFingerprint.cs:41-56`).
4. The transaction is disposed without a commit, so nothing is written and **no second event** is created.

Test-asserted (Docker, not run): `ReceiveStock_SequentialRetryReturnsOriginalResultWithoutRepeatingMutation`
(`StockOperationTests.cs:18`). Unit-tested and run: `ReceiveStock_RepeatedKeyReturnsStoredResultWithoutRepeatingMovement`
in `InventoryCommandHandlerTests`.

### 6.4 Crash and recovery timeline (worked example)

| t | Event | DB state | Kafka |
| --- | --- | --- | --- |
| 0 s | `ReserveStock` commits | outbox row: `published_at` NULL | — |
| 0.2 s | Publisher A claims | `lease_id`=A, `lease_until`=60.2 s | — |
| 0.25 s | Produce succeeds | unchanged | message #1 |
| 0.26 s | **Process A crashes** before `MarkPublished` | the lease is held | — |
| 0.26–60.2 s | No replica can claim the row (lease active) | — | — |
| ≥ 60.2 s | Publisher B (a restart or another replica) claims and produces | `lease_id`=B | **message #2 (same `EventId`)** |
| next | B marks it published | `published_at` set | — |

Recovery latency after a crash is therefore bounded by the lease duration (60 s) plus the idle poll interval (1 s).
This is Inference from the constants. The duplicate is expected and must be absorbed by consumers.

---

## 7. Design patterns and principles

| Pattern | Where | Notes |
| --- | --- | --- |
| **Transactional Outbox** | `outbox_messages` + `OutboxPublisher` | Polling-publisher variant |
| **Competing consumers over a table** | `FOR UPDATE SKIP LOCKED` claims | Multiple replicas can share the outbox |
| **Lease / fencing token** | `lease_id` predicate on every acknowledgement | Protects DB state from stale owners (Kleppmann's fencing-token idea) |
| **Idempotency key with stored response** | `inventory_operation_requests` | Replay-stable responses |
| **Lock hierarchy** | L1 → L2 → L3 → L4 | Deadlock avoidance by ordering |
| **Unit of Work** | `IInventoryUnitOfWork` over the scoped DbContext | The atomicity boundary is explicit in every handler |
| **Result type instead of exceptions** | `InventoryResult<T>` / `InventoryError` | Early returns without a commit ⇒ rollback |
| **Quarantine (dead letter in place)** | `dead_lettered_at` column | The DLQ lives in the same table, so there is no extra topic |
| **Whitelist deserialization** | `InventoryIntegrationEventDeserializer` | A contract boundary: unknown types are never published |
| **Ports and adapters** | `IOutboxMessageRepository` (Application) vs `OutboxMessageRepository` (Infrastructure) | The Application layer only knows `AddAsync`. Publishing is purely an infrastructure concern. |

---

## 8. Architectural decisions and trade-offs (including KL-21/22/23 re-evaluated)

| Decision | Likely rationale (documented / *inferred*) | Trade-off |
| --- | --- | --- |
| Polling publisher inside the API process | *No extra deployable; works with plain PostgreSQL; easy to test (the tests call `PublishBatchAsync` directly)* | Polling latency (≤ 1 s idle), DB load from polling, and publisher capacity scales with API replicas |
| Batch size 1 | Documented in code: "A one-message claim avoids aging later messages while a batch is published sequentially" (`OutboxPublisher.cs:16`) | Throughput is bounded by roughly one claim transaction, one produce round trip, one update, and one metrics query per message (Inference; nothing measured) |
| Lease 1 min, fixed; no lease renewal | *Simple* | Must exceed the worst-case publish time, which it does not by default (§10.4) |
| Exponential backoff, quarantine after 10 attempts | Bounded retries; poison isolation | A long Kafka outage quarantines **valid** messages (§10.5) |
| **KL-21 re-evaluated:** a bare `ProducerConfig` | Probably "use the defaults" | **Durability is equivalent to Catalog's.** librdkafka 2.15.0 defaults to `acks=-1` (all) (External, consistent with O6). What is actually missing is idempotence (W4 duplicates) and an explicit `message.timeout.ms`. Given that the outbox is at-least-once anyway, the missing idempotence adds duplicates of a kind consumers must already handle. **Low impact.** |
| **KL-21 re-evaluated:** key = event type name | It doubles as the **type discriminator**: there is no `event-type` header and no type field in the payload, so the key tells consumers how to deserialize (Inference from O1) | No per-entity ordering. At most **4 distinct keys**, so at most 4 partitions are ever used, and all reservations of the busiest event type share one partition (Inference from partitioner semantics, External). This is the real limitation: it caps consumer parallelism and gives no ordering. |
| **KL-22 re-evaluated:** Release/Fulfill have no idempotency key | The reservation's state machine already makes the *effect* idempotent: a second Release changes nothing and writes no event (Test-asserted, Docker: `ConcurrentReleasesOfOneReservationReleaseExactlyOnce`, `StockReservationWorkflowTests.cs:75`, asserts 1 release event) | The **response** is not replay-stable. A client retrying after a lost response gets `FailedPrecondition` and must call `GetStockReservation` to learn whether *it* succeeded or a concurrent Fulfill won. That is a usability and contract gap, not a correctness defect. Severity lowered to L. |
| **KL-23 re-evaluated:** Adjust, Return, and Transfer emit no events | The design note scopes events to "the receive and reservation lifecycle handlers" (`ConcurrencyStrategy.md:31-34`), so this is **documented intent** | The event stream is **not a complete ledger** of on-hand changes. A consumer cannot maintain an accurate availability projection from events alone. Whether that matters depends on consumers, and none exist in the repository (KL-27). Kept as L, reframed as scope. |
| READ COMMITTED + explicit locks, instead of SERIALIZABLE | *Predictable blocking instead of serialization-failure retries; no retry loop needed* (`ConcurrencyStrategy.md:22-24`) | Throughput per balance is serialized. Hot SKUs queue on L3. The behavior is deterministic and easy to reason about. |
| Stored result snapshot for idempotency | Replay-stable responses | Records are kept **forever**: there is no TTL or cleanup (§10.6) |

**Should the event ordering be fixed?** It depends on what the events are for. If they are *notifications* ("go look
at reservation X"), unordered at-least-once delivery is acceptable: consumers re-read state through
`GetStockReservation`. If they are meant to drive a *state-replicating projection*, the design is insufficient. It
would need an entity key (reservation ID or balance identity), a per-entity sequence number, and a publisher that
does not let later messages for the same key overtake a failed one. The repository does not say which role is
intended (open question).

---

## 9. What the implementation does well

1. **Correct atomicity at the right boundary.** Every state change that emits an event writes the outbox row in the same
   transaction, and the failure path is tested with an injected trigger (§2.1).
2. **A crash-safe claim protocol.** A short claim transaction, plus a lease, plus fenced acknowledgements. Every
   transition is guarded by `lease_id` and `published_at IS NULL`, so stale owners cannot corrupt state. The tests
   cover the hard cases: re-claim while the old owner is processing, an expired but unclaimed lease, and DB-ack failure.
3. **The availability decoupling is real.** A Kafka outage does not fail inventory commands; it only grows the outbox
   backlog. Compare direct publishing, where every command would fail or would need its own retry logic.
4. **A sound lock hierarchy.** It includes the non-obvious advisory lock for rows that do not exist yet, deterministic
   multi-row ordering, and correct reliance on READ COMMITTED re-reads. Each concurrency claim has a dedicated
   concurrent test.
5. **Three appropriate idempotency mechanisms.** Each is matched to its operation. Replays never emit events. The
   fingerprint is canonicalized and the conflict detection is explicit (`AlreadyExists`).
6. **Poison handling is separate from transient failures.** Bad payloads and unknown types are quarantined
   immediately; only publish failures retry. This is precisely the distinction Topic 01 found missing in Catalog's
   consumer (KL-33).
7. **An honest contract.** `ConcurrencyStrategy.md` states at-least-once delivery and the consumer's deduplication
   duty. The `EventId` is stable across duplicates (Runtime-confirmed O4; Test-asserted W1/W2).
8. **Observability built in.** The pending gauge, the oldest-pending-age gauge (the key SLO signal for an outbox), and
   the quarantine count and counters are registered with OpenTelemetry (`Apis/Inventory/nShop.Inventory.Api/Program.cs:56`).
9. **Test design.** Database triggers inject failures at exact points (outbox insert, publish acknowledgement), with a
   real PostgreSQL. That is a technique worth copying.

---

## 10. What could be improved

### 10.1 No per-entity ordering, and limited partition parallelism (KL-21, reframed)
- **Evidence:** §2.6; Runtime-confirmed O1.
- **Impact:** consumers cannot rely on order or reconstruct it. At most 4 partitions are used.
- **Options:**
  - Key by entity (reservation ID; or `tenant:wh:variant` for balance events) and move the type into a header. This is
    a breaking change for any consumer that reads the key as the type.
  - Add a per-entity sequence: the balance row has no version today; one would need to be added.
  - Make the claim skip **all later messages of a key** whose earlier message is pending retry. That needs an entity
    key column.
- **Trade-off:** each option adds schema and complexity. Notification-style consumers do not need any of it.
- **Confidence:** High (Observed and Runtime-confirmed). The impact is conditional on consumer needs.

### 10.2 Producer configuration is implicit (KL-21, durability part downgraded)
- Set `Acks=All`, `EnableIdempotence=true`, and an explicit `MessageTimeoutMs` shorter than the lease (§10.4), so the
  guarantees do not depend on library defaults that could change between versions.
- **Cost:** trivial.
- **Confidence:** High for the facts (O6 plus librdkafka 2.15.0 docs). Today's durability is already `acks=all` by default.

### 10.3 Retry responses for Release/Fulfill (KL-22, lowered to L)
- **Options:**
  - Make a repeated Release on an already-Released reservation return success with the current reservation
    (natural idempotency in the response).
  - Or accept an idempotency key, as the other mutations do.
- **Trade-off:** the first option blurs "I released it" vs. "someone else released it" (usually harmless). The second
  adds storage.

### 10.4 Lease shorter than the producer's worst-case delivery time (KL-24, strengthened)
- **Evidence:**
  - The lease is 60 s (`OutboxPublisher.cs:15`).
  - librdkafka's default `message.timeout.ms` is 300 000 ms (External, librdkafka 2.15.0 `CONFIGURATION.md`), so
    `ProduceAsync` can legitimately run for up to 5 minutes when brokers are slow or unreachable.
  - `lease_until` is computed from the **app host clock** of the claimer and compared against the **app host clock of
    other claimers** (`OutboxMessageRepository.cs:31-32`, `:39-42`), so clock skew between replicas shortens or
    lengthens the effective lease.
- **When it matters:** only with ≥ 2 API replicas. A single process publishes sequentially and never competes with itself.
- **Impact:** W3 duplicates, and both replicas burn produce attempts on the same message.
- **Options:**
  - Set `message.timeout.ms` well below the lease (e.g. 30 s).
  - Or compute leases with the database clock (`now()`).
  - Or renew the lease while publishing.
- **Confidence:** High for the configuration facts. The duplicate itself is Test-asserted (Docker, not run).

### 10.5 Quarantine is terminal, with no requeue path (new KL-38)
- **Evidence:** after 10 failed attempts, `dead_lettered_at` is set (`OutboxPublisher.cs:72`). Nothing in the
  repository clears it (grep: no reset code). With Kafka unreachable, each attempt can take up to 300 s plus backoff
  (1 + 2 + … + 256 = 511 s), so a ~58-minute outage quarantines a **valid** message permanently. This is Inference
  from the constants and External defaults.
- **Impact:** silent loss of the event for downstream consumers, although the quarantined-count metric and gauge do
  make it visible.
- **Options:**
  - Make the attempt budget time-based (e.g. 24 h).
  - Classify broker-unavailable errors separately (do not count them, or pause).
  - Provide an operator "requeue quarantined" command.
- **Same lesson as Topic 01 KL-33:** an outage is not a poison message.

### 10.6 Unbounded growth: published outbox rows and idempotency records (new KL-37)
- **Evidence:**
  - No code deletes published rows or old `inventory_operation_requests` (grep across `Apis/Inventory`: no
    `ExecuteDelete`, `RemoveRange`, or `DELETE FROM`).
  - `GetMetricsSnapshotAsync` runs after **every** `PublishBatchAsync`, about once per second when idle. It aggregates
    counts over the whole table (`OutboxMessageRepository.cs:98-124`). `QuarantinedCount` counts
    `dead_lettered_at IS NOT NULL` over all rows.
- **Impact (Inference; neither the SQL plan nor table sizes were measured):**
  - The claim query stays index-assisted. Its composite index leads with `published_at`, so `IS NULL` can use it.
  - The metrics aggregate may degrade toward a full scan as the table grows.
  - Idempotency records grow with every keyed request.
- **Options:**
  - A retention job: delete rows `published_at < now - N days`, and keep idempotency records for at least the
    maximum client retry window.
  - Partial indexes such as `WHERE published_at IS NULL`.
  - Compute metrics on a timer instead of per batch.
- **Exercise 5** shows how to verify this with `EXPLAIN`.

### 10.7 Outbox events carry no entity sequence, and EventIds are random v4
- `StockReservedIntegrationEvent.Create` uses `Guid.NewGuid()` (`StockReservedIntegrationEvent.cs:42`), while
  `IntegrationEvent`'s default constructor uses a time-ordered v7 (`nShop.Core/IntegrationEvent/IntegrationEvent.cs:11-15`).
- This is harmless for deduplication. It is a missed opportunity for natural time-sortability, and it is inconsistent
  across the codebase.
- **Confidence:** High; the impact is Low.

---

## 11. Failure scenarios and edge cases

| # | Scenario | Behavior | Status |
| --- | --- | --- | --- |
| F1 | The outbox insert fails | The entire business transaction rolls back | Test-asserted (Docker, not run) |
| F2 | Kafka is down for minutes | Commands still succeed. The backlog grows. Each message retries with backoff; one publisher loop can block for up to `message.timeout.ms` per attempt. | Observed + External; Inference on timing |
| F3 | Kafka is down for more than ≈ 1 h | Messages reach 10 attempts and are quarantined (KL-38) | Inference |
| F4 | A publisher crashes after the produce, before the ack | A duplicate with the same `EventId` after the lease expires (W1) | Test-asserted (Docker, not run) |
| F5 | The DB fails during `MarkPublished` | The exception propagates and the loop waits 5 s. The message is re-published after the lease expires (W2). It is not counted as a Kafka failure. | Test-asserted (Docker, not run) |
| F6 | Two replicas and a slow broker | A lease re-claim while the first is still producing, giving a duplicate (W3) | Test-asserted (Docker, not run) mechanism + External timing |
| F7 | Poison payload or unknown type in the outbox | Immediate quarantine; never published | Test-asserted (Docker, not run) + Runtime-confirmed O5 |
| F8 | A client retries Receive after a timeout | The stored result is returned; no second mutation or event | Test-asserted (Docker) + unit-tested (run) |
| F9 | A client retries Release after a timeout | `FailedPrecondition`; no second event (KL-22) | Observed; unit-tested (run): `ReleaseReservation_ReturnsInvalidStateWithoutChangingBalance` |
| F10 | Concurrent reservations exceed the stock | One succeeds; the other gets `InsufficientAvailableQuantity` | Test-asserted (Docker, not run) |
| F11 | Opposing transfers | Both complete; no deadlock | Test-asserted (Docker, not run) |
| F12 | A message fails once, then a later event for the same reservation is ready | The later event is published first | Observed (claim predicate) |
| F13 | Host clock steps backwards | Later events get older `created_at` values, so the publication order inverts (single host); leases expire early or late | Inference |
| F14 | Shutdown mid-publish | Not recorded as a failure; the lease expires and the message is re-published (W5) | Observed + Inference |
| F15 | Schema missing (fresh Aspire DB) | Every command fails `Internal`, and the publisher loop logs errors every 5 s (KL-31) | Observed |

---

## 12. Alternative designs

| Criterion | **A. Current: polling outbox** | **B. CDC (Debezium on the PostgreSQL WAL, outbox event router)** | **C. Direct Kafka publish in the handler** | **D. Kafka transactions** |
| --- | --- | --- | --- | --- |
| Atomic state + event | Yes (same DB transaction) | Yes (still writes an outbox row; CDC only replaces the poller) | **No:** the dual write returns | **No, on their own.** Kafka transactions make *Kafka-to-Kafka* (consume-transform-produce) atomic; they cannot include a PostgreSQL commit (External) |
| Delivery | At-least-once | At-least-once (connector restarts replay from the last stored offset) | At-most-once or phantom, depending on order | Exactly-once *within Kafka*; still at-least-once from the DB's point of view |
| Ordering | Created-at order at best; broken by retries, multiple replicas, and the type key | **Commit (WAL) order**; routing by an aggregate-ID column gives per-entity order | Per call | n/a |
| Latency | ≤ 1 s idle poll + produce | Typically sub-second; no polling (Inference) | Lowest | — |
| DB load | A claim transaction per message, a metrics aggregate per batch, a lease UPDATE | Reads the WAL; one INSERT per event, with no updates. Requires logical replication slots; **a stalled connector retains WAL and can fill the disk** (External) | None | — |
| Operational complexity | Lowest (in-process) | High: Kafka Connect cluster, connector configuration, slot monitoring, schema of the routed topics | Lowest, but correctness must be handled elsewhere | High (transactional IDs, zombie fencing, `read_committed` consumers) |
| Failure recovery | Leases + backoff + quarantine | Connector offset recovery; the slot must be preserved across failover | None | — |
| Testability | Excellent (call `PublishBatchAsync` in tests) | Needs a Connect + PostgreSQL environment | Easy, but there is nothing safe to test | — |
| When to prefer | Modest volume, no Connect platform, strong team familiarity with SQL | High volume, strict per-entity ordering, an existing Kafka Connect platform, or many outbox tables | Only when losing events is acceptable (telemetry) | Stream processors that consume and produce Kafka |

**Assessment.** For a single service with modest throughput and no existing Kafka Connect platform, A is the right
choice. Its weaknesses (ordering, quarantine policy, retention) are fixable *inside* A at low cost. B becomes
compelling when ordering per entity and throughput matter, and when the organization already operates Kafka Connect.
C is ruled out by the reliability requirements the authors explicitly chose. D is often misunderstood as an
outbox replacement, which it is not.

---

## 13. Cross-topic connections

### 13.1 Catalog relay vs. Inventory outbox (the same problem, different sources of truth)

| Aspect | Catalog (Topic 01 / Topic 02) | Inventory (this topic) |
| --- | --- | --- |
| Source of truth | EventStoreDB stream. **The event *is* the state**, so there is no separate outbox: the event store acts as the outbox. | PostgreSQL rows. The event is a *derived* row written alongside the state. |
| Atomicity | A single append (`EventStoreDBRepository`) | A single DB transaction including the outbox row |
| Who tracks progress | The EventStoreDB server-side subscription checkpoint (periodic) | A per-row `published_at` plus the lease |
| Duplicate windows | Periodic checkpoint, crash before ack, message timeout | W1–W5 |
| Concurrency of publishers | `maxSubscriberCount: 1`, `DispatchToSingle` (one consumer) | Many replicas through `SKIP LOCKED` + leases |
| Poison handling | Park (EventStoreDB parked stream) | Quarantine column |
| Kafka key | **Stream ID**, so per-aggregate partitioning | **Event type name**, so no per-entity partitioning |
| Producer config | Explicit `acks=all` + idempotence | Defaults (`acks=all` implicitly, no idempotence) |
| Event identity across duplicates | EventStoreDB event UUID (`x-event-id`) | Outbox `MessageId` = `EventId` |
| Consumer-side dedup in the repo | Only projection root creation (Topic 01) | None (there are no consumers) |
| Ordering failure mode | `Nack(Retry)` can reorder (KL-17) | Retry backoff skips the message; multiple replicas; the type key |

**Lesson:** both pipelines are "a log in the source database, plus a tailer that copies it to Kafka". Catalog gets
ordering metadata nearly for free, because streams carry revisions. Inventory would have to *add* a sequence to get
the same thing.

### 13.2 Other connections

- **Topic 01, consumer side.** Everything Topic 01 says about idempotent `apply`, revision guards, and the difference
  between poison and outage applies to any future consumer of `inventory.events`. Here, the absence of a sequence
  number would prevent the revision-guard technique.
- **[Topic 04: Event sourcing](./04-event-sourcing-and-cqrs.md).** An event-sourced aggregate has no dual write for its *own* state, but it still
  needs a relay for *integration* events.
- **[Topic 03: Kafka delivery guarantees](./03-kafka-consumers-retry-dlq.md).** Producer idempotence covers W4 only. Exactly-once semantics need
  transactions *and* a Kafka-native source.
- **Distributed transactions.** The outbox is the practical alternative to 2PC/XA across a DB and a broker. It trades
  atomic visibility for eventual consistency plus consumer idempotency.
- **[Topic 06: Database concurrency](./06-concurrency-control.md).** §2.4 is a compact case study of advisory locks, row locks, and lock ordering.

---

## 14. Real-world engineering lessons

1. **Find the second resource.** Any command that "updates the DB and tells someone" has a dual write. Name it explicitly.
2. **The outbox moves the problem, it does not delete it.** You trade lost or phantom events for duplicates, and
   duplicates are the cheaper failure because they can be deduplicated by a stable ID.
3. **Leases need a budget.** The lease must exceed the worst-case critical-section time, including library timeouts you
   did not configure. Fences protect your database, not the outside world.
4. **Lock what does not exist yet.** Row locks cannot serialize inserts of a missing row. Advisory locks on the logical
   key (or `INSERT ... ON CONFLICT`) can.
5. **Order locks globally.** A documented hierarchy, plus sorting multi-key acquisitions, prevents a whole class of
   deadlocks without retry logic.
6. **Choose the idempotency mechanism per operation.** Stored results for non-deterministic responses, natural keys for
   creations, and state guards for transitions. Make retry *responses* stable too, not only *effects*.
7. **A partition key is a semantic decision.** Keying by type was convenient for deserialization, but it gave away
   ordering and parallelism. Put types in headers and entities in keys.
8. **Outages and poison messages need different budgets.** Count attempts for poison, measure time for outages, and
   always give operators a way back from quarantine.
9. **Do not rely on library defaults for guarantees.** `acks=all` happens to be the librdkafka default today. Make it
   explicit, so a version change or a reviewer cannot silently weaken it.
10. **Make retention part of the design.** Outbox and idempotency tables are logs; logs need retention and a story for
    their metrics queries.

Questions a Staff engineer would ask in review:

- What does each consumer assume about order and uniqueness, and where is that written down?
- What is the worst-case time between a commit and its publication, and between a crash and its recovery?
- What does on-call do when `oldest_pending_age` grows? When `quarantined.count` is above 0?
- How do these tables look after a year?

---

## 15. Practical exercises

| # | Exercise | Hints and locations | Expected outcome |
| --- | --- | --- | --- |
| 1 | Run `dotnet restore --configfile nuget.config; dotnet run --no-restore` in `tools/verification/topic-05-outbox` and map O1–O6 to §2.6, §2.7, and §8 | Harness `Program.cs` | You can explain why O1 implies "no per-reservation ordering" and why O6 implies `acks=all` |
| 2 | With Docker, run `OutboxPublisherTests` and add a test: two replicas; replica A's produce takes 70 s (use `BlockingEventBus`); assert the duplicate | `Tests/nShop.Inventory.IntegrationTests/OutboxPublisherTests.cs:672-720`, `:757-778` | A reproduction of W3 under the **real** lease (no manual expiry) |
| 3 | Draw the lock wait-for graph for: Release(R) ∥ Reserve(same balance) ∥ Transfer(wh→wh2). Prove there is no cycle. | §2.4; `ReleaseStockReservationCommandHandler.cs:29-49`; `TransferStockCommandHandler.cs:68-75` | A proof by lock order; identify which transaction waits on which lock |
| 4 | Explain what would break if `BeginTransactionAsync` used `IsolationLevel.RepeatableRead`. Consider `ReceiveStock` racing with a concurrent `ReserveStock`. | §2.4; `InventoryDbContext.cs:72-77` | Serialization failures (`40001`) under concurrent updates, and the absent retry loop that would then be needed |
| 5 | With Docker: insert 1M published rows, then `EXPLAIN ANALYZE` the claim query and the metrics aggregate (capture the SQL with EF logging) | `OutboxMessageRepository.cs:27-37`, `:98-124` | Evidence for or against KL-37; a proposal for a partial index plus a retention job |
| 6 | Redesign the Kafka key and headers for entity ordering without breaking existing consumers: dual-publish? a version header? a new topic? | `KafkaEventBus.cs:15-29`; §10.1 | A migration plan that names the breaking change and a rollout sequence |
| 7 | Design a requeue command for quarantined messages: authorization, ordering, safety against re-poisoning | `OutboxMessage.cs:44-53`; `OutboxMessageRepository.cs:70-96` | A script or endpoint that resets `dead_lettered_at`, `attempt_count`, and `next_attempt_at` for selected rows, with an audit trail |
| 8 | Sketch the Debezium alternative: outbox table columns for the event router (aggregate type and ID), slot monitoring, failover | §12 | An operational-readiness checklist; a cost comparison with fixing A |
| 9 | Write a consumer contract for `inventory.events`: deduplication store, ordering assumptions, handling of "Released before Reserved" | §2.6–2.7; Topic 01 §2.3 | A short design doc a consumer team could implement |

---

## 16. Self-assessment questions

<details><summary>1. Name the three dual-write orderings and their failure outcomes.</summary>
Commit then publish loses events. Publish then commit creates phantom events. Publishing inside an open transaction
that later fails to commit also creates phantom events (§2.1).</details>

<details><summary>2. Which writes are inside Inventory's atomicity boundary, and which are outside?</summary>
Inside: the balance, the reservation or movement, the idempotency record, and the outbox row. Outside: the Kafka
produce and the client receiving the response (§2.2).</details>

<details><summary>3. Why claim, then commit, then publish, instead of publishing while holding FOR UPDATE?</summary>
Holding a row lock and a transaction across a network call couples Kafka latency to database contention, connection
usage, and vacuum. A lease replaces the long lock (§2.3).</details>

<details><summary>4. What does the lease_id fence protect, and what can it not protect?</summary>
It protects the database outcome from stale owners. It cannot recall a Kafka message a stale owner already produced
(§2.3, W3).</details>

<details><summary>5. Why is an advisory lock taken before SELECT ... FOR UPDATE on the balance?</summary>
FOR UPDATE cannot lock a row that does not exist yet. The advisory lock serializes creators of the same balance (§2.4).</details>

<details><summary>6. Why does the design rely on READ COMMITTED re-reading after the lock?</summary>
Each statement gets a new snapshot, so the FOR UPDATE that runs after the advisory lock sees the previous holder's
commit. Under REPEATABLE READ, the snapshot is older (§2.4).</details>

<details><summary>7. Can client retries create duplicate Kafka events? Can the publisher?</summary>
Client retries cannot: replay paths return before any outbox insert and never commit. The publisher can, through
W1–W5 (§2.5, §2.7).</details>

<details><summary>8. Two events for the same reservation: what ordering does a consumer get, and why?</summary>
None is guaranteed. The keys differ (the type name), a retried message is overtaken by later ones, and multiple
replicas publish concurrently (§2.6).</details>

<details><summary>9. Is the bare ProducerConfig a durability risk?</summary>
Not by default: librdkafka 2.15.0 defaults to acks=all. It lacks idempotence (W4 duplicates) and leaves message.timeout
at 300 s, which exceeds the 60 s lease (§8, §10.2, §10.4).</details>

<details><summary>10. Is KL-22 (no idempotency key on Release/Fulfill) a correctness defect?</summary>
No. The effect is idempotent through the state machine, and no duplicate event is written. The retry *response* is not
stable (§8).</details>

<details><summary>11. Why do Kafka transactions not replace the outbox here?</summary>
They cannot include a PostgreSQL commit. They make Kafka-to-Kafka processing atomic, not DB-to-Kafka (§12).</details>

<details><summary>12. What is the main operational risk of Debezium compared with polling?</summary>
A stalled or deleted connector keeps a replication slot that retains WAL, which can fill the database disk. It also
adds a Kafka Connect platform to operate (§12).</details>

<details><summary>13. Compare how Catalog and Inventory identify an event across duplicates.</summary>
Catalog uses the EventStoreDB event UUID, carried as `x-event-id`. Inventory uses the outbox MessageId, which equals
the payload's EventId (§13.1).</details>

---

## 17. Related topics and further reading

**In this knowledge base:** [Topic 01: projection idempotency and ordering](./01-projection-idempotency-ordering-consistency.md) ·
[AI: inventory](../ai/services/inventory.md) · [AI: messaging-map](../ai/messaging-map.md) ·
[AI: known-limitations](../ai/known-limitations.md) (KL-21…KL-25, KL-31, KL-37, KL-38) ·
[ConcurrencyStrategy.md](../../../Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/ConcurrencyStrategy.md) ·
Topics 02, 03, 04, 06, and 07 in the [learning index](./README.md).

**External references** (the vendor behavior used above is marked External):

- librdkafka v2.15.0 `CONFIGURATION.md` (defaults for `acks`, `enable.idempotence`, `message.timeout.ms`,
  `message.send.max.retries`, `partitioner`):
  <https://github.com/confluentinc/librdkafka/blob/v2.15.0/CONFIGURATION.md>. Consulted 2026-12-14; it matches the
  loaded native library (O6).
- PostgreSQL documentation: explicit locking (`FOR UPDATE`, `SKIP LOCKED`, advisory locks) and transaction isolation
  (READ COMMITTED semantics). Not re-read in this session; treat specifics as Unverified.
- Chris Richardson, *Microservices Patterns*: "Transactional outbox" and "Polling publisher" / "Transaction log
  tailing" (also at microservices.io).
- Debezium documentation: the outbox event router and PostgreSQL replication slots. Not re-read; Unverified.
- Martin Kleppmann, *Designing Data-Intensive Applications*: ch. 8 (fencing tokens, clocks) and ch. 11 (log-based
  messaging).
- Apache Kafka documentation: idempotent producer and transactions (scope of exactly-once semantics).
