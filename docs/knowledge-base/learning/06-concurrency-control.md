# Topic 06: Concurrency Control — Optimistic vs Pessimistic, Across Every Layer

> **Topic:** How nShop prevents lost updates, oversell, double processing, and deadlocks · **Difficulty:** Advanced · **Estimated study time:** 3–4 hours
> **Components:** `EventStoreDBRepository` (optimistic), Inventory repositories and handlers (pessimistic), MongoDB root creation (unique index), outbox claims (`SKIP LOCKED` + leases), Kafka partition ownership, the EventStoreDB subscription group
> **Last verified:** 2026-12-14 (Batch 1 status/prerequisite clarification 2026-12-15) · **Status:** Source-reviewed and statically verified (Observed) in the 2026-12-14 Phase 3 session. Inventory unit tests (58/58 recorded then) use fakes and do not exercise database locks; database-level concurrency behavior was **Test-asserted (Docker, not run in that session)**. Deadlock-freedom is an Inference from lock-order analysis. A later accepted A4 closure record (2026-12-15, commit `503bd05`) reports Inventory IntegrationTests 162/162 including Docker/Testcontainers; Batch 1 did not rerun it. Not learner mastery or production readiness.
> **Related:** this topic is the authoritative home for the Inventory lock hierarchy, isolation, and deadlock analysis (§2.4) · [Topic 04](./04-event-sourcing-and-cqrs.md) (revisions) · [Topic 07](./07-idempotent-apis.md) (idempotency built on these locks) · [Topic 05](./05-transactional-outbox.md) (outbox claims and leases) · [Topic 01](./01-projection-idempotency-ordering-consistency.md) · [Learning index](./README.md)

---

## 1. Learning objectives

1. Classify concurrency-control mechanisms (optimistic, pessimistic, single-writer by partitioning, idempotent
   convergence) and place each mechanism in nShop on that map.
2. Explain **why** Catalog uses optimistic and Inventory uses pessimistic control. Each choice follows from the
   expected contention and the cost of retrying.
3. Analyze conflict *handling*, not just detection. Where do conflicts go after they are detected?
4. Reason about lock duration, contention on hot keys, waits without timeouts, and lock ordering.
5. Identify the missing second line of defense (version tokens) and when it matters.

**Mandatory prerequisites:** [Topic 04 §2.3](./04-event-sourcing-and-cqrs.md#23-revisions-and-version) (stream revisions) and basic SQL transactions.

**Recommended background:** basic PostgreSQL isolation/locking concepts. Topic 05 is **not** required: this topic
explains the Inventory locks itself and is placed before the outbox/idempotency application topics in the learning path.

---

## 2. Fundamental concepts

### 2.1 The concurrency-control map of nShop

| Resource | Hazard | Mechanism | Style | Evidence |
| --- | --- | --- | --- | --- |
| Catalog aggregate stream | Lost update (two commands decide on the same revision) | Expected stream revision on append | **Optimistic** | `Infrastructure/EventStore/nShop.Infrastructure.EventStore.EventStoreDB/EventStoreDBRepository.cs:99-104` |
| Inventory balance | Oversell, lost update, duplicate creation | Advisory lock + `SELECT … FOR UPDATE` + CHECK constraints | **Pessimistic** | §2.4 below |
| Inventory reservation | Concurrent release vs fulfill | Row lock + state guard | Pessimistic | `Apis/Inventory/nShop.Inventory.Application/Handlers/ReleaseStockReservationCommandHandler.cs:29-38` |
| Idempotency record | Two requests with the same key | Advisory lock on the key + primary key | Pessimistic + constraint | `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Repositories/InventoryOperationRequestRepository.cs:9-19` |
| Outbox row | Two publishers on one message | `FOR UPDATE SKIP LOCKED` claim + lease + fenced updates | Pessimistic claim + optimistic fence | Topic 05 §2.3 (handlers only *insert* outbox rows, so they never wait on a publisher's locks) |
| MongoDB root document | Duplicate creation | `_id` unique index + classification | **Constraint-based** (insert-or-detect) | Topic 01 §6.1 |
| MongoDB non-root updates | Stale overwrite | **None** (KL-13) | — | Topic 01 §10.2 |
| Kafka partition | Two consumers processing the same offsets | Group partition ownership (single writer) | Partitioned single-writer | Topic 03 §2.5. This breaks down during rebalances. |
| EventStoreDB subscription group | Two relays on one group | `maxSubscriberCount: 1` | Single active consumer | Topic 02 §10.4 |

### 2.2 Optimistic vs pessimistic: the decision rule

| Factor | Favors optimistic | Favors pessimistic |
| --- | --- | --- |
| Conflict probability | Low (edits to different products) | High (many orders hitting one SKU's balance) |
| Retry cost | Cheap (reload and re-decide) | Expensive or user-visible |
| Store capability | Append-only log with expected revision (EventStoreDB) | RDBMS with row and advisory locks (PostgreSQL) |
| Hold time | — | Short, local transactions with no remote calls inside the lock |

Catalog commands are admin-style edits on distinct aggregates, so conflicts are rare and optimistic control fits.
Inventory reservations concentrate on hot balances, where optimistic retries would thrash, so pessimistic control fits.
**Both choices fit their domains** (Inference from the domain shape; no load data exists in the repository).

### 2.3 Optimistic in Catalog: detection is solid, handling is not

Detection: `AppendToStreamAsync(stream, expectedRevision, events)` throws `WrongExpectedVersionException` when another
writer appended first (External: EventStoreDB semantics). Test-asserted (Docker, not run):
`Should_Reject_Concurrent_Update_When_Expected_Revision_Is_Stale`
(`Tests/nShop.Catalog.IntegrationTests/EventStoreDB/EventStoreDBTests.cs:278`).

Handling varies by handler (Observed):

| Handler | On a conflict | gRPC result |
| --- | --- | --- |
| `UpdateProduct` | Caught → `ResultError("ConcurrencyConflict")` (`Handlers/Commands/UpdateProductCommandHandler.cs:37-50`) | `Internal` (no status mapping for it) |
| `AddVariant`, `UpdateVariant`, `UpdateVariantPrice`, `AddVariationDimensions` | Generic `catch (Exception)` → failure carrying `ex.Message` (`Handlers/Commands/AddVariantCommandHandler.cs:56-60`) | `Internal`, with the message leaked |
| Publish, unpublish, category handlers | Not caught | Unhandled exception (KL-02) |

The handler paths above are relative to `Apis/Catalog/nShop.Catalog.Api/`.

No handler retries. A well-behaved client would have to retry, but the status codes don't tell it to, because none of
them is `Aborted`.

### 2.4 Pessimistic in Inventory: duration, contention, timeouts

- **Duration.** The locks are held from the first `pg_advisory_xact_lock` until `COMMIT`. Inside that window there are
  only local DB round trips: no Kafka call (the outbox defers it), no external HTTP. That is the right discipline:
  **never do remote I/O while holding a lock** (Topic 05 §2.3 applies the same rule to the outbox publisher).
- **Contention.** Throughput on one balance is bounded by 1 / (transaction duration), since every operation on a hot
  SKU serializes on L3 (Inference; not measured).
- **No timeouts.** There is no `lock_timeout`, no `statement_timeout`, no `CommandTimeout` override, and no gRPC
  deadline in the code (grep: no matches). A request waiting on a hot lock waits until the PostgreSQL default (no lock
  timeout) or until cancellation propagates from the caller. Npgsql's default command timeout of 30 s may apply to
  each blocked statement (External, Unverified here).
- **Deadlocks.** Lock ordering prevents them (Topic 05 §2.4). PostgreSQL would also detect a cycle and abort one
  transaction, which the handlers would surface as `Internal` (External + Observed).

### 2.5 No version token behind the locks

`StockBalanceRepository.UpdateAsync` calls `dbContext.StockBalances.Update(balance)`
(`Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Repositories/StockBalanceRepository.cs:52-56`). EF marks
every column modified, and there is **no concurrency token** (`IsConcurrencyToken`, `xmin`, or a row version; grep: no
matches). Correctness rests entirely on every code path taking L3 and L4.

A future handler that forgets the locks would produce **silent lost updates**. The CHECK constraints catch only the
subset of those that produce negative or inconsistent quantities. Adding `xmin` as a concurrency token is cheap
defense in depth.

---

## 3. Problems solved

Lost updates on aggregates (Catalog), oversell (Inventory), duplicate creation under races (Inventory balances,
MongoDB roots), double publication by competing publishers (outbox), and deadlocks between opposing transfers.

## 4. Repository implementation

See the table in §2.1. The lock helpers are in `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Repositories/*`.
The optimistic append is in `EventStoreDBRepository.cs:90-111`.

## 5. Important source references

- `EventStoreDBRepository.cs:99-104` (expected revision); `UpdateProductCommandHandler.cs:37-50` (the only conflict mapping).
- `StockBalanceRepository.cs:9-18`, `:32-45`, `:52-56`; `Apis/Inventory/nShop.Inventory.Application/Handlers/TransferStockCommandHandler.cs:68-75` (ordered locks).

## 6. Execution flows

### 6.1 Two concurrent `UpdateVariantPrice` calls on one product

```mermaid
sequenceDiagram
  participant A as Request A
  participant B as Request B
  participant ES as EventStoreDB
  A->>ES: read stream (rev n)
  B->>ES: read stream (rev n)
  A->>ES: append expected n → ok (n+1)
  B->>ES: append expected n → WrongExpectedVersion
  B-->>B: generic catch → Failure(ex.Message) → gRPC Internal
```

### 6.2 Two concurrent `ReserveStock` calls on one SKU

Both take L1′ (different request IDs, so no wait). A takes L3 and B waits on L3. A reads with `FOR UPDATE`, reserves,
and commits. B then gets L3 and reads the updated row (READ COMMITTED gives a fresh snapshot per statement), finds the
stock insufficient, and fails cleanly. Test-asserted (Docker, not run): `ConcurrentReservationsCannotOversellAvailableStock`.

## 7. Design patterns and principles

Optimistic offline lock (expected version), pessimistic lock with lock ordering, single writer per partition,
claim-with-lease, constraint as backstop, and the "no remote I/O under lock" rule.

## 8. Architectural decisions and trade-offs

| Decision | Trade-off |
| --- | --- |
| Optimistic for Catalog | No blocking; conflicts become client-visible errors (and are mapped poorly) |
| Pessimistic for Inventory | Deterministic and correct under hot contention; throughput serialized per SKU; waits have no explicit bound |
| Advisory locks on hashed keys | They lock rows that don't exist yet; 32-bit hash collisions add false contention (negligible) |
| No version token | Less code; no safety net for unlocked paths |

## 9. What the implementation does well

1. Each store's mechanism matches its strength: expected revisions in EventStoreDB, locks and constraints in
   PostgreSQL, and `_id` uniqueness in MongoDB.
2. Inventory keeps lock windows free of remote I/O.
3. Lock ordering is documented and tested.
4. The outbox combines a short pessimistic claim with an optimistic fence (Topic 05).

## 10. What could be improved

| # | Issue | Option | Confidence |
| --- | --- | --- | --- |
| 10.1 | Catalog conflicts map to `Internal` or escape (KL-02) | Catch `WrongExpectedVersionException` centrally → `Aborted`; optionally retry N times when the command is re-decidable | High |
| 10.2 | No lock or statement timeouts, no gRPC deadlines | `SET LOCAL lock_timeout`, client deadlines, propagated cancellation | High (Observed absence) |
| 10.3 | No version token in Inventory | `xmin` concurrency token as a backstop | High |
| 10.4 | MongoDB updates without CAS (KL-13) | A revision-guarded filter (Topic 01 §10.2) | High |
| 10.5 | Hot-SKU throughput | Measure first. Options: shorter transactions, sharded counters, or reservation batching. | Low (no data) |

## 11. Failure scenarios

| Scenario | Behavior | Status |
| --- | --- | --- |
| Concurrent Catalog commands on one aggregate | One fails (detection correct; mapping poor) | Observed + Test-asserted (Docker, not run) |
| 100 concurrent reservations on one SKU | Serialized; no oversell; latency grows linearly (Inference) | Test-asserted for 2 (Docker, not run) |
| A request holding locks hangs (DB stall) | Others wait without an explicit timeout | Observed absence |
| A future handler without locks | Silent lost update | Inference |
| Kafka rebalance mid-processing | Two members process the same message | Topic 03 §2.5 |

## 12. Alternative designs

| Alternative | Applies to | Note |
| --- | --- | --- |
| Optimistic concurrency + retry loop in Inventory (`xmin`) | Low-contention SKUs | Thrashes on hot SKUs |
| `SERIALIZABLE` isolation + retry on `40001` | Inventory | Correct without explicit locks; needs a retry loop and has abort costs |
| Atomic conditional UPDATE (`SET reserved = reserved + q WHERE on_hand - reserved >= q`) | Reserve | Fewer round trips, and no explicit row lock is needed for the check. Creation and idempotency still need locks. |
| Single-writer actor per SKU | Extreme hot keys | Infrastructure cost |
| Automatic retry of Catalog commands on conflict | Catalog | Safe because commands re-decide on fresh state |

## 13. Cross-topic connections

Topic 05 (the lock hierarchy in depth), Topic 04 (revisions), Topic 01 (projection CAS), Topic 03 (partition
ownership), Topic 07 (idempotency builds on these locks).

## 14. Real-world engineering lessons

1. Pick the mechanism per resource, by contention and retry cost.
2. Detection without good handling is half a solution. Map conflicts to retryable statuses.
3. Bound every wait with a lock timeout or a deadline.
4. Keep a version token as a safety net, even under locks.
5. Never hold a lock across a network call.

## 15. Practical exercises

| # | Exercise | Location |
| --- | --- | --- |
| 1 | Rewrite `ReserveStock` as a single conditional UPDATE. What still needs the advisory lock? | `ReserveStockCommandHandler.cs:54-68` |
| 2 | Add `xmin` as a concurrency token in a scratch branch; remove `AcquireLockAsync` from one handler; observe `DbUpdateConcurrencyException` under the Docker tests | `StockBalanceConfiguration.cs` |
| 3 | Design central conflict handling for Catalog (status `Aborted` + retry policy) | `Apis/Catalog/nShop.Catalog.Api/CatalogApi.cs:67-80` |
| 4 | Estimate hot-SKU throughput given a measured transaction duration; propose a mitigation | §2.4 |

## 16. Self-assessment questions

<details><summary>1. Why optimistic for Catalog and pessimistic for Inventory?</summary>Low contention with cheap re-decision vs hot contention where retries would thrash.</details>
<details><summary>2. What protects Inventory if a handler forgets the locks?</summary>Only the CHECK constraints, and only partially. There is no version token.</details>
<details><summary>3. How does a Catalog client learn it should retry after a conflict?</summary>It cannot reliably. Conflicts surface as Internal or as unhandled exceptions.</details>
<details><summary>4. Why must no remote I/O happen under a lock?</summary>Remote latency turns into lock hold time, contention, and connection exhaustion.</details>

## 17. Further reading

- Martin Fowler, *Patterns of Enterprise Application Architecture*: Optimistic Offline Lock, Pessimistic Offline Lock
- PostgreSQL documentation: explicit locking, advisory locks, `lock_timeout`
- Npgsql/EF Core documentation: concurrency tokens (`xmin`)
