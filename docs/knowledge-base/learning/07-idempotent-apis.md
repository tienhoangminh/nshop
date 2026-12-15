# Topic 07: Idempotent APIs — Making Retries Safe

> **Topic:** What happens when a client retries a command whose response was lost · **Difficulty:** Intermediate · **Estimated study time:** 2–3 hours
> **Components:** Inventory handlers and `OperationRequestFingerprint`; Catalog command handlers and aggregates; the gRPC clients
> **Last verified:** 2026-12-14 (Batch 1 status/prerequisite clarification 2026-12-15) · **Status:** Verified for source review and recorded 2026-12-14 Phase 3 unit tests (`nShop.Inventory.UnitTests` 58/58 at that snapshot, including `OperationRequestFingerprintTests` and handler replay tests). Concurrent duplicate Docker/Testcontainers tests were **Test-asserted and not run in that session**; a later accepted A4 closure record (2026-12-15, commit `503bd05`) reports Inventory IntegrationTests 162/162 including Docker/Testcontainers, not rerun by Batch 1. Not learner mastery or production readiness.
> **Related:** [Topic 05 §2.5](./05-transactional-outbox.md#25-idempotency-three-different-mechanisms) (Inventory mechanisms in depth) · [Topic 06](./06-concurrency-control.md) (the locks idempotency relies on) · [Topic 01 §2.3](./01-projection-idempotency-ordering-consistency.md#23-idempotency-comes-in-different-classes) (idempotency on the consumer side) · [Learning index](./README.md)

---

## 1. Learning objectives

1. Define idempotency for **effects** and for **responses**, and explain why both matter to a client that timed out.
2. Compare the techniques: client-supplied idempotency keys with stored results, natural keys, state-machine guards,
   and absolute-value operations.
3. Explain how concurrency control (Topic 06) makes deduplication itself race-free.
4. Audit every RPC in nShop for retry safety, and understand the consequences where it is missing (new **KL-43**).
5. Design idempotency-key retention and conflict semantics.

**Mandatory prerequisites:** [Topic 05 §2.5](./05-transactional-outbox.md#25-idempotency-three-different-mechanisms) and [Topic 06 §2.4](./06-concurrency-control.md#24-pessimistic-in-inventory-duration-contention-timeouts).

**Recommended background:** client timeout/retry semantics and basic HTTP/gRPC idempotency concepts; this topic applies
the mechanisms to nShop's Inventory/Catalog RPCs.

---

## 2. Fundamental concepts

### 2.1 The client's dilemma

A client sends a command, the connection drops, and the client cannot know whether the server committed. Retrying is
safe **only if** the operation is idempotent. Not retrying is safe **only if** the client can afterwards find out what
happened. gRPC clients in this repository configure **no automatic retry policy**:

- `Apis/Catalog/nShop.Catalog.Client/CatalogClientRegistrationExtensions.cs`
- `Apis/Inventory/nShop.Inventory.Client/InventoryClientRegistrationExtensions.cs:14-19`

Retries are therefore the caller's decision.

### 2.2 Four techniques

| Technique | Effect idempotent | Response stable | Cost | nShop |
| --- | --- | --- | --- | --- |
| Client key + payload fingerprint + stored result | Yes | **Yes** (returns the original snapshot) | A table + retention | Inventory Receive, Adjust, Return, Transfer |
| Natural key (a client-provided entity identity) | Yes | Mostly (returns the *current* state) | A unique index | Inventory Reserve (`ReservationRequestId`) |
| State-machine guard | Yes | **No** (the second call fails) | None | Inventory Release/Fulfill; Catalog Publish/Unpublish |
| Absolute-value write ("set X to v") | Converges | Yes | None | Catalog Update* (but see §2.4) |

### 2.3 Inventory (summary; details in Topic 05 §2.5)

- Keys are scoped by `(tenant, operation type, key)`. The table's primary key enforces this
  (`Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Configurations/InventoryOperationRequestRecordConfiguration.cs:21-26`).
- The fingerprint is a SHA-256 over length-prefixed canonical fields, with decimals normalized through `G29`
  (`Apis/Inventory/nShop.Inventory.Application/OperationRequestFingerprint.cs:15-32`). Unit-tested and run:
  `DecimalValue_NormalizesEquivalentScaleRepresentations` and `Create_ChangesWhenAnyCanonicalFieldChanges`.
- **Same key and same fingerprint** returns the stored snapshot. **Same key and different fingerprint** returns
  `IdempotencyConflict`, which maps to gRPC `AlreadyExists`.
- A deduplicated retry **never writes an outbox row** (Topic 05 §2.5).
- Concurrency safety: the advisory lock on the key serializes same-key requests, so exactly one of them executes.
  Test-asserted (Docker, not run): `ReceiveStock_ConcurrentIdenticalRequestsCommitOnceAndReturnSameResult` and
  `ReceiveStock_ConcurrentDifferentPayloadsWithSameKeyHaveOneWinner`
  (`Tests/nShop.Inventory.IntegrationTests/StockOperationTests.cs:65`, `:91`).
- Release and Fulfill: the effect is idempotent, but the response is not (KL-22).

### 2.4 Catalog: audit of retry safety (new KL-43)

| RPC | Retry after a lost response | Evidence |
| --- | --- | --- |
| `CreateProduct`, `CreateCategory` | **Creates a second aggregate.** The ID is generated server-side (GUID v7) on every call. | `Apis/Catalog/nShop.Catalog.Api/Handlers/Commands/CreateProductCommandHandler.cs:16`; `Apis/Catalog/nShop.Catalog.Api/Handlers/Commands/CreateCategoryCommandHandler.cs:24` |
| `AddVariant` | **Adds a second variant** with a new server-generated ID | `Apis/Catalog/nShop.Catalog.Api/Handlers/Commands/AddVariantCommandHandler.cs:36` |
| `AddVariationDimensions` | **Adds the dimension again.** `Apply(VariationDimensionAddedEvent)` appends without checking the name for uniqueness. The duplicated dimension changes what `AddVariant` will accept. In the read model, the duplicate `$addToSet` is a no-op, which is dead-lettered (KL-15). | `Apis/Catalog/nShop.Catalog.Abstractions/Aggregates/Product.cs:351-362`; validator `Apis/Catalog/nShop.Catalog.Api/Handlers/Commands/AddVariationDimensionCommandHandler.cs:62-69` |
| `UpdateProduct`, `UpdateCategory`, `UpdateVariant`, `UpdateVariantPrice` | The effect converges (absolute values), but **a new event is appended each time**. The read model then sees no-op updates, so `UpdateVariant`/`UpdateVariantPrice` duplicates are dead-lettered (KL-15). | `Apis/Catalog/nShop.Catalog.Abstractions/Aggregates/Product.cs:73-92`, `:152-190` |
| `PublishProduct`/`UnpublishProduct` | The second call throws in `Apply` ("already published"), and the exception escapes unhandled (KL-02) | `Apis/Catalog/nShop.Catalog.Abstractions/Aggregates/Product.cs:275-293` |
| `PublishCategory`/`UnpublishCategory` | No guard: another event is appended, and the state stays the same | `Apis/Catalog/nShop.Catalog.Abstractions/Aggregates/Category.cs:66-86`, `:108-120` |

**Consequence:** a client that retries Catalog writes on timeouts creates duplicate products, categories, variants, and
dimensions. A client that does not retry may lose writes it cannot confirm, especially because reads are eventually
consistent and may legitimately return `NotFound` right after a successful create (Topic 01 §2.9).

### 2.5 Idempotency keys need retention, scope, and conflict rules

- **Retention.** Keys must outlive the longest client retry window. Inventory keeps them forever (KL-37), which is
  correct but grows without bound.
- **Scope.** Per tenant and per operation type, so the same UUID used for Receive and for Adjust does not collide.
  Test-asserted (Docker, not run): `AdjustAndReturn_RetriesAreDeduplicatedWithinTheirOperationTypes`
  (`StockOperationTests.cs:189`).
- **Conflict.** Reuse with a different payload must be an error, not a silent replay. Inventory implements this.

---

## 3. Problems solved / 4. Implementation / 5. References

| Concern | Source |
| --- | --- |
| Fingerprint and snapshot | `Apis/Inventory/nShop.Inventory.Application/OperationRequestFingerprint.cs` |
| Key-based handler | `Apis/Inventory/nShop.Inventory.Application/Handlers/ReceiveStockCommandHandler.cs:38-101` |
| Natural-key handler | `Apis/Inventory/nShop.Inventory.Application/Handlers/ReserveStockCommandHandler.cs:37-52` |
| Idempotency table | `inventory_operation_requests` (PK = tenant, op, key; CHECK hash length = 64) |
| Catalog create handlers (no key) | `Apis/Catalog/nShop.Catalog.Api/Handlers/Commands/Create*CommandHandler.cs` |

---

## 6. Execution flow: same-key race

```mermaid
sequenceDiagram
    participant A as Receive (key K, qty 5)
    participant B as Receive retry (key K, qty 5)
    participant DB as PostgreSQL

    A->>DB: BEGIN
    A->>DB: Advisory lock (tenant, ReceiveStock:K)

    B->>DB: BEGIN
    B->>DB: Advisory lock (same key)
    Note over B,DB: Wait for A to release lock

    A->>DB: No existing record found
    A->>DB: Mutate stock
    A->>DB: INSERT idempotency record
    A->>DB: INSERT outbox message
    A->>DB: COMMIT
    Note over A,DB: Advisory lock released

    DB-->>B: Lock acquired
    B->>DB: Find existing record
    DB-->>B: Record found with matching hash
    B->>B: Return stored snapshot
    B->>DB: ROLLBACK
```

---

## 7. Design patterns and principles

The Idempotency Key pattern (as popularized by payment APIs), Idempotent Receiver (EIP), natural keys, and state
machines as guards.

## 8. Architectural decisions and trade-offs

| Decision | Trade-off |
| --- | --- |
| Inventory stores result snapshots | Replay-stable responses; storage grows (KL-37) |
| Reserve uses its request ID as a natural key | No extra table; a replay returns the *current* reservation, not the original response |
| Catalog generates IDs server-side | A simpler API; creation cannot be made idempotent without changing the contract |
| State guards without stable responses | No storage; ambiguous retry outcomes |

## 9. What the implementation does well

Inventory's keyed operations are a textbook implementation: scoped keys, canonical fingerprints, conflict detection,
concurrency-safe locking, atomic record and effect, and no duplicate events on replay.

## 10. What could be improved

| # | Issue | Option | Confidence |
| --- | --- | --- | --- |
| 10.1 | KL-43: Catalog creates and adds are not retry-safe | Accept a client-supplied ID or request ID (`AddAsync` with `NoStream` then becomes natural deduplication: a retry gets `WrongExpectedVersion`, which can be mapped to "already exists, same payload?") | High |
| 10.2 | Dimension names are not unique within a product | Check in the command method | High |
| 10.3 | Unstable responses for state transitions (KL-22; Catalog publish) | Treat "already in the target state" as success | High |
| 10.4 | Idempotency retention (KL-37) | A TTL job sized to the retry window | High |
| 10.5 | Update commands append no-op events | Skip raising the event when nothing changed | Medium |

## 11. Failure scenarios

| Scenario | Outcome | Status |
| --- | --- | --- |
| Inventory receive retried | Same result, no second effect or event | Unit-tested (run) + Test-asserted (Docker) |
| Inventory key reused with a different quantity | `AlreadyExists` | Test-asserted (Docker) |
| Catalog `CreateProduct` retried | Duplicate product | Observed |
| Catalog `AddVariationDimensions` retried | Duplicate dimension; a DLQ record in the projection | Observed + Runtime-confirmed (KL-15 path, Topic 01 S3) |
| Catalog `PublishProduct` retried | Unhandled exception | Observed |

## 12. Alternative designs

| Alternative | Note |
| --- | --- |
| An `Idempotency-Key` gRPC metadata header handled by an interceptor | Centralizes keys for all RPCs; needs response caching |
| Client-generated aggregate IDs | The simplest fix for event-sourced creates |
| Conditional requests (`expected_version` in the request) | Lets clients retry updates safely and detect concurrent edits |
| Exactly-once via transactional message processing | Not applicable to synchronous RPC |

## 13. Cross-topic connections

Topic 05 (keys + outbox), Topic 06 (locks), Topic 01 (consumer-side idempotency: the same problem one hop later),
Topic 04 (create via `NoStream`).

## 14. Real-world engineering lessons

1. Design every mutating RPC with the question "what if this is retried?"
2. A response-stable replay is the gold standard; an effect-only guarantee forces extra reads.
3. Let clients choose identities for creations whenever possible.
4. Deduplication must be concurrency-safe: lock or constrain the key.

## 15. Practical exercises

| # | Exercise | Location |
| --- | --- | --- |
| 1 | Redesign `CreateProduct` with a client-supplied ID; map `WrongExpectedVersion` on `NoStream` to a replay | `CreateProductCommandHandler.cs`; `EventStoreDBRepository.cs:72-88` |
| 2 | Write a unit test proving that `AddVariationDimensions` twice creates duplicate dimensions | `Product.cs:136-150`, `:351-362` |
| 3 | Specify the retention window for `inventory_operation_requests` from the client retry policy | KL-37 |
| 4 | Make Release idempotent in its response; decide how to report "fulfilled by someone else" | `Apis/Inventory/nShop.Inventory.Application/Handlers/ReleaseStockReservationCommandHandler.cs:35-38` |

## 16. Self-assessment questions

<details><summary>1. Why is "effect idempotent" not enough for a client?</summary>The client cannot tell success from failure without another read when the retry returns an error.</details>
<details><summary>2. Why must deduplication be locked?</summary>Two concurrent same-key requests could both see "no record" and both execute.</details>
<details><summary>3. Which Catalog RPCs create duplicates on retry?</summary>CreateProduct, CreateCategory, AddVariant, and AddVariationDimensions.</details>
<details><summary>4. How could EventStoreDB itself deduplicate creates?</summary>Use client-supplied IDs: a second AddAsync with NoStream fails with WrongExpectedVersion.</details>

## 17. Further reading

- Stripe API documentation: "Idempotent requests"
- IETF draft: "The Idempotency-Key HTTP Header Field"
- gRPC documentation: retry policy and status code semantics
