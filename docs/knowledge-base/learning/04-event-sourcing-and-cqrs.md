# Topic 04: Event Sourcing and CQRS in Catalog

> **Topic:** Aggregates persisted as event streams; separate read models · **Difficulty:** Intermediate (§2.5–2.7 are Advanced) · **Estimated study time:** 3–4 hours
> **Components:** `Apis/Catalog/nShop.Catalog.Abstractions/Aggregates/*`, `DomainEvents/*`, `Infrastructure/EventStore/nShop.Infrastructure.EventStore.EventStoreDB/EventStoreDBRepository.cs`, `nShop.Core/SeedWork/*`, `nShop.Core/Default*Mapper.cs`, `Apis/Catalog/nShop.Catalog.Api/Handlers/*`
> **Last verified:** 2026-12-14 (Batch 1 prerequisite/technical/status clarification 2026-12-15) · **Status:** Verified for source review and recorded non-Docker test evidence in the 2026-12-14 Phase 3 session (`CategoryDataIntegrityTests` 4/4 and `CatalogApiMappingTests`); `EventStoreDBTests` (KurrentDB, Docker) was not run in that session. This is not learner mastery or production readiness.
> **Related:** [AI: catalog-write](../ai/services/catalog-write.md) · [Topic 02](./02-reliable-event-relay.md) (why the store doubles as the outbox) · [Topic 01](./01-projection-idempotency-ordering-consistency.md) (the read side) · [Topic 06](./06-concurrency-control.md) (optimistic vs pessimistic) · [Learning index](./README.md)

---

## 1. Learning objectives

1. Explain event sourcing: state as a left fold over an ordered stream, with commands that produce new events.
2. Trace the **load → decide → append** cycle in this repository and identify its consistency boundary.
3. Understand **stream revisions** as optimistic-concurrency tokens, and how `Version` is maintained here.
4. Recognize what is a **persisted contract** (event type names, JSON property names and types) and what is *not*
   (the C# class hierarchy), plus the evolution technique the repository uses (read-time normalization of
   `ParentId`).
5. Evaluate where invariants live (in `Apply` vs before the event is raised) and the consequences for replay.
6. Separate the CQRS pieces in Catalog: command model, event store, relay, projections, query API.
7. Weigh event sourcing against the state-based approach used by Inventory (setting up Topic 08).

**Mandatory prerequisites:** practical .NET service experience (MediatR request handlers, gRPC services,
`System.Text.Json`), basic DDD (aggregates/invariants), and C# pattern matching (`switch` on types). No prior
event-sourcing knowledge is assumed. This is the recommended first applied topic: later topics are referenced only as
optional deep dives, and every term below is defined before it is used.

**Recommended background:** relational/database basics and basic distributed-concurrency vocabulary; the topic focuses
on Catalog's event-store implementation and replay trade-offs.

**Key terms**

| Term | Meaning in this repository |
| --- | --- |
| Aggregate | A consistency boundary loaded, changed, and saved as one unit: `Product` or `Category` |
| Domain event | An immutable fact such as `ProductPublishedEvent`, stored in EventStoreDB (namespace `nShop.Catalog.DomainEvents`) |
| Stream / revision | The ordered list of one aggregate's events; each event's 0-based position is its *revision* |
| Fold (`Project` / `Apply`) | Rebuilding state by applying every stored event in order. `Project(object)` is the type switch; private `Apply(XEvent)` methods do the mutation |
| Pending events | Events raised by a command but not yet appended (`PendingEvents`) |
| Expected revision | The revision the writer believes is the stream's last one; EventStoreDB rejects the append if it is not (optimistic concurrency) |
| CQRS | Separate models for writes (aggregates + event store) and reads (query-optimized copies) |
| Read model / projection | A query-shaped copy (MongoDB, Elasticsearch, Redis) built asynchronously from the events |
| Relay | Code in `Catalog.Api` that tails EventStoreDB and republishes events to Kafka (deep dive: Topic 02) |
| `$all` | EventStoreDB's system-wide stream containing every event of every stream |
| Upcasting / tolerant reader | Accepting old stored data by converting or ignoring it at read time, instead of rejecting it |

---

## 2. Fundamental concepts (tied to the repository)

### 2.1 State as a fold

`Product` and `Category` implement `IAggregate` (`nShop.Core/SeedWork/IAggregate.cs`). Each has:

- private `Apply(XEvent)` methods that mutate state;
- a `Project(object)` switch that routes replayed events to them;
- a pending-events list (`PendingEvents`).

**Loading** reads the stream forward from revision 0 and calls `Project` for each event
(`Infrastructure/EventStore/nShop.Infrastructure.EventStore.EventStoreDB/EventStoreDBRepository.cs:19-58`).
**Deciding** calls a command method such as `Product.Publish()`, which builds an event, calls `Apply` on it, and
appends it to `_changes` (`Apis/Catalog/nShop.Catalog.Abstractions/Aggregates/Product.cs:94-103`). Because the
command calls the same `Apply` that replay uses, a guard in `Apply` rejects the command *before* the event reaches
`_changes`. **Saving** appends `PendingEvents` to the stream (`EventStoreDBRepository.cs:72-111`), and the handler
then calls `ResetEvents()`.

### 2.2 Stream, type, and payload conventions (persisted contracts)

| Element | Convention | Source | Consequence |
| --- | --- | --- | --- |
| Stream name | The aggregate GUID as a string, with **no category prefix** | `nShop.Core/DefaultStreamNameMapper.cs` | No `$ce-Product` category streams; subscribers must read `$all` (Topic 02 §2.8) |
| Event type | The CLR `FullName` of the runtime type, e.g. `nShop.Catalog.DomainEvents.ProductPublishedEvent` | `nShop.Core/DefaultEventTypeNameMapper.cs:26-29`; called with `e.GetType()` at `EventStoreDBRepository.cs:79`, `:95` | Renaming or moving a class breaks history (KL-05) |
| Type resolution | `Type.GetType`, then a scan of all loaded assemblies; only successful lookups are cached | `DefaultEventTypeNameMapper.cs:9-24` | An unknown type resolves to `null` (§2.6). A miss is not cached, so every unknown event rescans all assemblies (Inferred cost) |
| Payload | `System.Text.Json` with default options, serialized with the runtime type: a flat JSON object of all public properties, including inherited ones; no type discriminator | `EventStoreDBRepository.cs:80`, `:96`; read back at `:69` | A renamed property is **silently** read as its default value (unknown JSON members are ignored, missing ones keep defaults — Vendor Documented STJ default); added properties are tolerated; a changed property type throws |
| IDs | GUID v7, generated **server-side** in the handler | `Apis/Catalog/nShop.Catalog.Api/Handlers/Commands/CreateProductCommandHandler.cs:16`; `nShop.Shared/GuidHelpers.cs` | Time-ordered keys; creation is not idempotent (KL-43) |

#### Is the class hierarchy a persisted contract? (No.)

`ProductUpdatedEvent` has no members of its own and inherits everything from `ProductCreatedEvent`
(`Apis/Catalog/nShop.Catalog.Abstractions/DomainEvents/ProductUpdatedEvent.cs:3`). What EventStoreDB stores for an
update is only (1) the type string `nShop.Catalog.DomainEvents.ProductUpdatedEvent` and (2) a flat JSON object with
the inherited properties (`ProductId`, `Timestamp`, `Name`, …, `Price`, `TenantId`). Nothing in either records the
base class: there is no `$type`/`JsonDerivedType` metadata anywhere in `Apis/`, `Infrastructure/`, or `nShop.Core/`
(Statically Verified by grep). The projection relay copies the same type name (`event-type` header) and the original
bytes into Kafka (`Apis/Catalog/nShop.Catalog.Api/Publishing/ProjectionEventRelayHandler.cs:112-118`).

Consequence: removing the inheritance and redeclaring the same properties (and `ITenancyEntity`) on
`ProductUpdatedEvent` changes **no persisted byte** and reads every historical event unchanged. Even dropping `Price`,
which `Product.Update` never sets (`Product.cs:76-88`, so stored updates carry `"Price":0`), would stay
read-compatible. What *would* change is **in-process dispatch**: every `is ProductCreatedEvent` test would stop
matching updates. Today that test misroutes updates in the MongoDB, Elasticsearch, and Redis handlers (KL-06, KL-11,
KL-12); after the change their dormant update branches would run instead, which is a behavior change to test, not a
data migration. `Product.Project` and the relay's switch put the derived case first and are unaffected. (Inferred
from the code paths above; not executed.)

### 2.3 Revisions and `Version`

EventStoreDB numbers events in a stream 0, 1, 2, … (External). The repository keeps `aggregate.Version` equal to the
**revision of the last event it knows about**:

- On load, every event sets `Version = EventNumber` (`EventStoreDBRepository.cs:42`).
- On create, `AddAsync` appends with `StreamState.NoStream` (`:76`) and sets `Version = NextExpectedStreamRevision`
  (the last appended revision).
- On update, `UpdateAsync` appends with `expectedRevision: version ?? aggregate.Version` (`:101`). This is exactly the
  "I decided based on revision *n*" assertion of optimistic concurrency.

**What happens on a conflict, and who handles it.** If any other append reached the stream after the load, the
EventStoreDB client throws `WrongExpectedVersionException` (Vendor Documented: the .NET client throws on append
failure by default). The repository does not catch it. In command handlers, only `UpdateProduct` catches it
(`Apis/Catalog/nShop.Catalog.Api/Handlers/Commands/UpdateProductCommandHandler.cs:37-50`) and returns a
`ResultError("ConcurrencyConflict")`, which `CreateRpcException` maps to `Internal`
(`Apis/Catalog/nShop.Catalog.Api/CatalogApi.cs:67-76`). Every other handler lets it escape. No gRPC interceptor or
MediatR pipeline behavior exists in `Catalog.Api` (grep), so ASP.NET Core gRPC returns `Unknown` with the generic
message "Exception was thrown by handler" (Vendor Documented, default `EnableDetailedErrors = false`). This is KL-02.
There is no automatic retry. A correct retry must **reload and re-decide**, not resend the same events, because the
decision itself may no longer be valid (for example, the product is now already published).

What the check guarantees, and what it does not:

- It detects *any* intervening append to the same stream, even a non-conflicting one (an unrelated variant change
  also aborts a publish). The granularity is the whole aggregate.
- It says nothing about other streams (§2.4).
- It is only as good as `Version`: if loading skipped an event (§2.6, KL-41), the check still passes.
- A create uses `StreamState.NoStream`, so it fails only if the stream already exists. With fresh v7 IDs that never
  happens, which is also why a retried create is not detected as a duplicate (KL-43).

The developers left comments asking about `Version` (`Apis/Catalog/nShop.Catalog.Abstractions/Aggregates/Product.cs:72`;
`Aggregates/Category.cs:19`). The answers:

- `Product.Create` sets `Version = 0` (`Product.cs:48`), and `Category()` starts at 1 (`Category.cs:20-23`). Both
  values are **irrelevant**: `AddAsync` uses `NoStream`, ignores `Version`, and then overwrites it.
- `Version` does not change in `Update` because it tracks *persisted* revisions, not pending ones.
- The `Category(IEnumerable<CategoryEvent>)` constructor (`:24-31`) counts events from 1 instead of using revisions. It
  has no callers (grep: only `new Category()` is used, at `Category.cs:36`).

### 2.4 The consistency boundary

One command is one append to one stream, so **atomicity and isolation hold per aggregate**. Cross-aggregate rules are
not enforced. Examples (Observed: no check exists):

- A `Product.CategoryId` can reference a category that doesn't exist or is unpublished (KL-44).
- Two products can share a slug.

That is the standard event-sourcing trade-off. Such rules need either a read-model check (racy) or a dedicated
aggregate or reservation pattern.

### 2.5 Where invariants live, and why it matters on replay

Invariants are checked **inside `Apply`**:

- `Apply(ProductPublishedEvent)` throws "Product is already published" (`Product.cs:275-283`).
- `Apply(VariantCreatedEvent)` validates the dimension values (`:305-349`).

The same `Apply` runs during replay, which has two consequences:

- (+) There is a single place for the state transition.
- (−) A rule tightened later can make **existing streams unloadable**. Replaying an old event that is now "invalid"
  throws, and every command on that aggregate fails. The common alternative is to validate in the command method
  *before* raising the event, and to keep `Apply` as an unconditional state transition ("events are facts that already
  happened").

The Category module shows the safe direction: `NormalizeLegacyParentId` (`Category.cs:146-147`) maps a legacy
`Guid.Empty` parent to `null`. It runs when events are raised (`:41`, `:58`) **and** when they are applied, including
on replay (`:96`, `:102`). The read-time use is a lightweight, value-level *upcast*: the JSON schema did not change
(`ParentId` is still a `Guid?`), but old values are tolerated instead of rejected. Runtime Verified (test executed in
Phase 3, `CategoryDataIntegrityTests` 4/4): `Replaying_legacy_empty_parent_id_preserves_root_category_semantics`
(`Tests/nShop.Catalog.IntegrationTests/CategoryDataIntegrityTests.cs:76-96`) deserializes a legacy payload and calls
`Category.Project` directly; it does not go through EventStoreDB.

### 2.6 Tolerant reader on load: unknown event types are skipped (Observed)

In `FindAsync`, when `CreateEvent` cannot resolve a type it returns `null` (`EventStoreDBRepository.cs:60-70`). The
fold lambda skips `Project` for that event, but the assignment `a.Version = e.Event.EventNumber` runs
unconditionally after the `if` (`:37-42`), so **`Version` still advances**. The aggregate loads with the latest
revision but without that event's effect. A subsequent command then passes the concurrency check and appends
decisions based on incomplete state (KL-41).

This looks like a tolerant-reader choice, but it is silent: nothing is logged. Contrast the projection relay, which
**parks** an unresolvable type that is still in the Catalog namespace
(`Apis/Catalog/nShop.Catalog.Api/Publishing/ProjectionEventRelayHandler.cs:70-77`; Topic 02 §2.8). The two
components disagree on how to treat the same condition. (If a class is moved *out of* `nShop.Catalog.DomainEvents`,
old persisted events retain the old Catalog namespace and become unresolvable, so both relays park them; **new**
events written under the moved namespace no longer match the Catalog namespace prefix and are acknowledged as foreign
by the relay classifier, `:60-66`.)

### 2.7 `FindAsync`'s `version` parameter means "start from"

`FindAsync<T>(id, version)` passes `version` as the **start position** of the forward read (`:21-24`). If a caller
passes a version, the aggregate is folded from a partial history and is wrong. Today every caller passes `null`, or
omits the argument (grep of `Apis/`: 12 call sites). This is a latent API trap (KL-42), and the parameter name
suggests the opposite meaning ("load at version").

### 2.8 CQRS in Catalog

```mermaid
flowchart LR
  C[gRPC command] --> H[MediatR command handler] --> A[Aggregate fold + decide]
  A -->|append, expected revision| ES[(EventStoreDB)]
  ES -->|persistent subscriptions on $all| R[Relays in Catalog.Api]
  R --> K[(Kafka)] --> S[SyncService]
  S --> M[(MongoDB)] & E[(Elasticsearch)] & RD[(Redis: written, never read)]
  Q[gRPC query] -->|FindProductById / FindCategoryById| M
  Q -->|FulltextSearch| E
```

| Side | Component | Store |
| --- | --- | --- |
| Command | `CatalogApi` → MediatR command handlers → aggregates | EventStoreDB |
| Publication | Relays (Topic 02) | Kafka |
| Projection | SyncService (Topic 01) | MongoDB, Elasticsearch, Redis |
| Query | `FindProductById`, `FindCategoryById` via `IReadModelSyncDataReader<T>` = `MongoDbReadModelSyncDataReader` (`Apis/Catalog/nShop.Catalog.Api/CatalogApi.Product.cs:61-65`; `Apis/Catalog/nShop.Catalog.ReadModels.MongoDb/CatalogMongoReadModelRegistrationExtensions.cs:16-21`); `FulltextSearch` (Elasticsearch, `CatalogApi.FulltextSearch.cs:23-27`) | read models |
| Unused | `FindCategoryByIdQueryHandler`, `GetCategoryQueryHandler` (query EventStoreDB directly) | — (KL-10) |

No gRPC read touches EventStoreDB (Statically Verified). The query side is eventually consistent, with no
read-your-writes guarantee (Topic 01 §2.9): a client that creates a product and immediately calls `FindProductById`
can get `NotFound`. Under Aspire the read side is empty unless SyncService is started separately (KL-18).

---

## 3. Problems event sourcing solves here

| Problem | How |
| --- | --- |
| Reliable publication without a dual write | The stream *is* the publication log (Topic 02 §2.1) |
| Several read shapes | Projections rebuilt from the log (Topic 01 §2.10) |
| Optimistic concurrency without locks | Expected stream revision |
| Audit and history | Every change is an immutable event with a `Timestamp` |

---

## 4. Repository implementation

| Concern | Source |
| --- | --- |
| Aggregate contract | `nShop.Core/SeedWork/IAggregate.cs`, `IDomainEvent.cs`, `DomainEvent.cs`; `nShop.Core/IProjection.cs` |
| Product aggregate | `Apis/Catalog/nShop.Catalog.Abstractions/Aggregates/Product.cs` (commands `:30-190`, `Project` `:192-244`, `Apply` `:248-408`) |
| Category aggregate | `Apis/Catalog/nShop.Catalog.Abstractions/Aggregates/Category.cs` |
| Events | `Apis/Catalog/nShop.Catalog.Abstractions/DomainEvents/*` (see [AI: catalog-write](../ai/services/catalog-write.md#important-types) for the hierarchy) |
| Repository | `EventStoreDBRepository.cs` (`FindAsync` `:19-58`, `AddAsync` `:72-88`, `UpdateAsync` `:90-111`, `DeleteAsync` = `UpdateAsync` `:113-117`) |
| Handlers | `Apis/Catalog/nShop.Catalog.Api/Handlers/Commands/*` |

---

## 5. Important source references

- Fold: `EventStoreDBRepository.cs:35-44`. Unknown type skipped: `:37`, `:60-70`.
- Optimistic append: `:99-104`.
- Replay switch with derived-first ordering: `Product.cs:192-244` (comment at `:196-197`).
- Read-time upcast: `Category.cs:146-147` (applied at `:96`, `:102`).

---

## 6. Execution flows

### 6.1 `PublishProduct`

```mermaid
sequenceDiagram
    participant G as CatalogApi (gRPC)
    participant H as PublishProductCommandHandler
    participant R as EventStoreDBRepository
    participant ES as EventStoreDB
    participant P as Product

    G->>H: mediator.Send(PublishProductCommand)
    H->>R: FindAsync<Product>(id)
    R->>ES: ReadStreamAsync(id, from 0)
    ES-->>R: events 0..n
    R->>P: Project(e_i) for each
    Note over R,P: Version = n

    H->>P: Publish()
    Note over P: Apply(ProductPublishedEvent)
    Note over P: Throws InvalidOperationException if already published (nothing appended)

    H->>R: UpdateAsync(id, product)
    R->>ES: Append(expectedRevision = n, [ProductPublishedEvent])

    alt someone appended n+1 meanwhile
        ES-->>R: WrongExpectedVersionException
        R-->>H: Exception propagates (not caught)
        H-->>G: Exception escapes, gRPC status Unknown (KL-02)
    else append succeeds
        ES-->>R: NextExpectedStreamRevision = n+1
        R-->>H: Version = n+1
        H->>P: ResetEvents()
        H-->>G: Result.Success
    end
```

Evidence: `Apis/Catalog/nShop.Catalog.Api/Handlers/Commands/PublishProductCommandHandler.cs:13-36`. On a conflict this
handler has **no catch**, so the exception escapes (KL-02; §2.3 for the resulting status). Only `UpdateProduct` maps
conflicts (Topic 06). Test-asserted (Docker, not run): `Should_Reject_Concurrent_Update_When_Expected_Revision_Is_Stale`
(`Tests/nShop.Catalog.IntegrationTests/EventStoreDB/EventStoreDBTests.cs:278`) exercises the repository directly, not
the handler.

### 6.2 Create

The handler generates a v7 ID (`CreateProductCommandHandler.cs:16`), calls `Product.Create`, then `AddAsync`
(`NoStream`). A second create with the same ID would fail, but the ID is never reused, so **retrying `CreateProduct`
creates a second product** (KL-43; Topic 07).

---

## 7. Design patterns and principles

| Pattern | Where |
| --- | --- |
| Event-sourced aggregate (Apply/When + pending changes) | `Product`, `Category` |
| Repository over an event store | `IEventRepository` / `EventStoreDBRepository` |
| Optimistic concurrency via expected version | `UpdateAsync` |
| CQRS | Command API + projected read models |
| Tolerant reader / upcasting | `NormalizeLegacyParentId`; skipping unknown types (silently) |
| Type-test dispatch | `Project` switch (correct ordering here; contrast KL-11) |

---

## 8. Architectural decisions and trade-offs

| Decision | Trade-off |
| --- | --- |
| CLR FullName as the event type | Zero mapping code; the namespace and class name become permanent public API (KL-05) |
| Bare GUID stream IDs | Simple; no category streams, so `$all` must be tailed (Topic 02) |
| No snapshots | Simple; load time grows with stream length (Inference; products with many variant changes) |
| Invariants in `Apply` | One place for logic; replay fragility (§2.5) |
| Default `System.Text.Json` options | No configuration; case-sensitive PascalCase forever |
| Server-generated IDs | Clients cannot make creation idempotent |
| Transient `IEventRepository` creating a client per resolution | Simple DI; a new gRPC channel per handler (KL-04) |

---

## 9. What the implementation does well

1. A small aggregate model whose state transitions do no I/O (some still throw; see §2.5), and a `Project` switch
   that handles the event inheritance correctly.
2. Real optimistic concurrency through expected revisions, never "last write wins".
3. Read-time upcasting of legacy data, with a test.
4. Publication via the log removes the dual write entirely.

---

## 10. What could be improved

| # | Issue | Evidence | Option | Confidence |
| --- | --- | --- | --- | --- |
| 10.1 | Unknown event types are skipped silently while `Version` advances | §2.6 | Fail fast, or log and mark the aggregate read-only | High (Observed) |
| 10.2 | `FindAsync(version)` means "start from" | §2.7 | Rename it, or implement "load up to version" | High |
| 10.3 | Invariants in `Apply` | §2.5 | Validate in command methods; make `Apply` unconditional | High (design) |
| 10.4 | Event inheritance (`ProductUpdatedEvent : ProductCreatedEvent`) | KL-06, KL-11 | Composition or independent classes. Not a persisted-contract change (§2.2): it changes only in-process dispatch, so it needs handler tests, not a data migration | High |
| 10.5 | Event type tied to the CLR name | KL-05 | An explicit type registry (`[EventType("product-published-v1")]`), mapped both ways | High |
| 10.6 | No snapshots | — | Add them when stream lengths warrant it (measure first) | Low (no data) |
| 10.7 | Conflict handling only in `UpdateProduct` | KL-02 | Map `WrongExpectedVersionException` → `Aborted` centrally, optionally with automatic retry | High |

---

## 11. Failure scenarios

| Scenario | Behavior | Status |
| --- | --- | --- |
| Concurrent publish | One append wins; the other throws `WrongExpectedVersionException`, which escapes as gRPC `Unknown` | Observed + Vendor Documented (status); repository-level conflict Test-asserted (Docker, not run) |
| An event class renamed within its namespace | New events use the new name. Historical events with the old name become unknown: aggregate loads skip them silently (§2.6, KL-41), and the relay parks them if it ever re-reads them (replay or reset) | Observed |
| An event class moved out of `nShop.Catalog.DomainEvents` | Old persisted events retain the old Catalog namespace and become unresolvable: aggregate loads skip them while `Version` advances, and the relay **parks** them. New events written under the moved namespace no longer match the Catalog prefix and are acknowledged as not Catalog-owned | Observed |
| An event property renamed | Old events load with the new property at its default value; no error anywhere | Observed + Vendor Documented (STJ default) |
| A rule tightened in `Apply` | Old streams may throw on load | Inference |
| `CreateProduct` retried after a timeout | Duplicate product | Observed |
| EventStoreDB down | Commands fail; no retry | Observed |

---

## 12. Alternative designs

| Alternative | When |
| --- | --- |
| State-based persistence plus an outbox (Inventory's approach, Topic 05) | When history and replay add little value; simpler queries |
| Event sourcing with snapshots | Long streams |
| Explicit event schema registry and upcasters | Long-lived systems with many consumers |
| Category-prefixed streams (`product-<id>`) | To enable `$ce-` subscriptions and per-type tooling |
| Client-supplied IDs | Idempotent creation |

---

## 13. Cross-topic connections

- Topic 01: projections fold the same events and must cope with duplicates and order. KL-11 is the inheritance
  hazard that `Project` avoids.
- Topic 02: the log as outbox.
- Topic 06: optimistic (here) vs pessimistic (Inventory).
- Topic 07: create idempotency.
- Topic 08: when to choose event sourcing.

---

## 14. Real-world engineering lessons

1. Event names and shapes are the most durable API you will ever ship. Choose them deliberately.
2. Keep `Apply` unconditional, validate before raising, and upcast on read.
3. Make "unknown event while loading" a loud failure, not a silent skip.
4. Make `expectedRevision` explicit in your repository API, and make conflicts a first-class result.

---

## 15. Practical exercises

| # | Exercise | Location | Outcome |
| --- | --- | --- | --- |
| 1 | Write a unit test that replays `[Created, Published, Published]` into a `Product` and observe the exception. Then explain which command would be blocked for that product, and why moving the check out of `Apply` fixes replay but not the command | `Product.cs:192-244`, `:275-283` | You understand replay fragility |
| 2 | Simulate a renamed event: a stream with an unknown type in the middle. What does `FindAsync` return, what is `Version`, and what will the next `UpdateAsync` do? *Needs EventStoreDB (Docker), because `EventStoreDBRepository` takes a real `EventStoreClient`.* **Non-Docker alternative:** copy the fold lambda (`:35-44`) into a test over a list of `(typeName, json, revision)` tuples using `DefaultEventTypeNameMapper` and `JsonSerializer` | `EventStoreDBRepository.cs:35-70` | A silent skip; decide on a policy (fail, log, or read-only) |
| 3 | Design an `[EventType]` registry migration that keeps existing CLR names readable | `DefaultEventTypeNameMapper.cs` | A two-way mapping with an alias table |
| 4 | Move `Product.Publish` validation into the command method; keep `Apply` unconditional | `Product.cs:94-103`, `:275-283` | A refactoring sketch plus tests |
| 5 | *Docker:* run `EventStoreDBTests` and add a test for concurrent `PublishProduct` through the handlers. **Non-Docker alternative:** give `PublishProductCommandHandler` a fake `IEventRepository` whose `UpdateAsync` throws `WrongExpectedVersionException` (pattern: `CapturingEventRepository` in `CategoryDataIntegrityTests.cs:98`), and predict the gRPC status before checking `CatalogApi.cs:67-76` | `EventStoreDBTests.cs:278`; `PublishProductCommandHandler.cs:29-31` | Observe how KL-02 surfaces |
| 6 | Remove the inheritance from `ProductUpdatedEvent` on a branch. List exactly what changes in EventStoreDB, in Kafka, and in each handler | §2.2; handlers cited in KL-11, KL-12 | You can tell a persisted contract from a code-level dependency |

---

## 16. Self-assessment questions

<details><summary>1. What does aggregate.Version represent here?</summary>The revision of the last persisted event that was loaded or appended (FindAsync sets it per event; Add/UpdateAsync set it from NextExpectedStreamRevision). Because UpdateAsync passes it as expectedRevision, it is the token that says "I decided based on this history".</details>
<details><summary>2. Why do the initial values Product.Version=0 and Category()=1 not matter?</summary>A new aggregate is saved with AddAsync, which asserts StreamState.NoStream instead of reading Version, and then overwrites Version with the appended revision. The initial value is never sent to EventStoreDB.</details>
<details><summary>3. What happens when a stream contains an event type the code no longer knows?</summary>CreateEvent returns null, Project is skipped, but Version is still set from that event's number. The aggregate therefore claims the latest revision with incomplete state, so the next append passes the concurrency check (KL-41). Nothing is logged.</details>
<details><summary>4. Why is checking invariants in Apply risky?</summary>Replay calls the same Apply. A rule tightened after events were stored can throw on historical events, making the aggregate unloadable and blocking every command on it; facts that already happened should not be re-validated.</details>
<details><summary>5. Which rules can this design not enforce atomically?</summary>Cross-aggregate rules, such as slug uniqueness or the existence of the referenced category (KL-44), because one command appends to exactly one stream and the expected-revision check covers only that stream.</details>
<details><summary>6. Does removing ProductUpdatedEvent's base class change stored data?</summary>No. Only the FullName and a flat JSON property bag are stored; neither records the base class. It changes in-process `is ProductCreatedEvent` dispatch in the sync handlers, which is why it needs handler tests rather than an event migration.</details>

---

## 17. Further reading

- Greg Young, *Versioning in an Event Sourced System* (upcasting, weak schemas)
- Vaughn Vernon, *Implementing Domain-Driven Design* (aggregates and consistency boundaries)
- EventStoreDB documentation: streams, expected revision, `$all`
