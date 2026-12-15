# Topic 08: Architecture Styles Compared — Event-Sourced CQRS vs Layered State-Based

> **Topic:** Two bounded contexts, two architectures: when each fits, what each costs · **Difficulty:** Advanced · **Estimated study time:** 2–3 hours
> **Components:** Catalog (API, `Catalog.Abstractions`, relay, SyncService, read models), Inventory (Domain → Application → Infrastructure → Api), `nShop.Core` (shared kernel), clients
> **Last verified:** 2026-12-14 (Batch 1 dependency/prerequisite correction 2026-12-15) · **Status:** Verified for static project-reference/folder/dependency review in the 2026-12-14 Phase 3 session; this topic synthesizes evidence from Topics 01–07 and 09–11. Not learner mastery or production readiness.
> **Related:** [AI architecture](../ai/architecture.md) · [AI repository-map § Project reference graph](../ai/repository-map.md#project-reference-graph) · [Topic 04](./04-event-sourcing-and-cqrs.md) · [Topic 05](./05-transactional-outbox.md) · [Topic 06](./06-concurrency-control.md) · [Learning index](./README.md)

---

## 1. Learning objectives

1. Describe each context's architecture precisely: its write model, read model, consistency, and dependency
   structure.
2. Judge **fit**: which domain forces justify event sourcing + CQRS for Catalog and a layered relational model for
   Inventory, and where each choice is stronger or weaker than its rationale.
3. Evaluate dependency direction, the shared kernel, and coupling (KL-30).
4. Compare operational cost, testability, and failure surface using evidence from earlier topics.
5. Argue alternatives for each context without defaulting to "more modern".

**Mandatory prerequisites:** [Topic 04](./04-event-sourcing-and-cqrs.md) and [Topic 05](./05-transactional-outbox.md).

**Recommended background:** [Topic 01](./01-projection-idempotency-ordering-consistency.md) and [Topic 06](./06-concurrency-control.md)
for the read-model and concurrency trade-offs compared here.

---

## 2. Fundamental concepts

### 2.1 The two architectures side by side

```mermaid
flowchart TB
  subgraph Catalog["Catalog: event-sourced CQRS"]
    direction LR
    CA[Catalog.Api<br/>gRPC + MediatR handlers] --> AGG[Aggregates in Catalog.Abstractions]
    CA --> ESDB[(EventStoreDB<br/>source of truth)]
    ESDB --> REL[Relay: 2 persistent subscriptions]
    REL --> K1[(Kafka: catalog<br/>integration events)]
    REL --> K2[(Kafka: catalog-projection<br/>domain events)]
    K2 --> SYNC[SyncService]
    SYNC --> MDB[(MongoDB)] & ES[(Elasticsearch)] & RD[(Redis)]
    CA -. reads .-> MDB & ES
  end
  subgraph Inventory["Inventory: layered, state-based"]
    direction LR
    IA[Inventory.Api<br/>gRPC + JWT] --> IAPP[Application<br/>handlers, ports]
    IAPP --> IDOM[Domain<br/>no dependencies]
    IINF[Infrastructure<br/>EF Core, repositories, outbox] --> IAPP & IDOM
    IINF --> PG[(PostgreSQL<br/>state + outbox)]
    IINF --> K3[(Kafka: inventory.events)]
  end
```

| Dimension | Catalog | Inventory |
| --- | --- | --- |
| Write model | Event-sourced aggregates; the stream **is** the state (Topic 04) | Rows mutated under pessimistic locks (Topic 06) |
| Concurrency | Optimistic: expected stream revision | Pessimistic: advisory locks + `FOR UPDATE` |
| Read model | Separate stores, built asynchronously (Mongo, Elasticsearch; Redis written but never read, KL-34) | The same tables, read in the same database |
| Read consistency | Eventual (Topic 01); the API reads Mongo/ES, not the stream | Strong (read your writes) |
| Event publication | Relay from the event store (Topic 02); no dual write | Transactional outbox (Topic 05) |
| Event contracts | Two: persisted domain events (also the projection contract) + public integration events | One: integration events, created in the application layer (`Apis/Inventory/nShop.Inventory.Application/Handlers/ReserveStockCommandHandler.cs:80-81`) |
| Moving parts at runtime | EventStoreDB, Kafka, MongoDB, Elasticsearch, Redis, relay, SyncService | PostgreSQL, Kafka, outbox publisher |
| Security and tenancy | None (KL-03) | Claim-based tenancy + A4-4B operation permissions (Development/IntegrationTest; Production blocked); four tenant layers (Topic 09) |

### 2.2 Dependency structure (Observed in `*.csproj`)

**Inventory follows the dependency rule.**

- `nShop.Inventory.Domain` has **no** project or package references (`Apis/Inventory/nShop.Inventory.Domain/nShop.Inventory.Domain.csproj`).
- The application layer references the domain, `nShop.Core`, `nShop.Security.Abstractions`, and MediatR
  (`Apis/Inventory/nShop.Inventory.Application/nShop.Inventory.Application.csproj`). It defines ports such as
  `IOutboxMessageRepository` and `IInventoryTenantContext`
  (`Apis/Inventory/nShop.Inventory.Application/Abstractions/IOutboxMessageRepository.cs`). The authorization policy
  itself remains Inventory-owned; the shared project supplies execution-context primitives (see Topic 09).
- Infrastructure implements the ports with EF Core and Kafka. The API composes everything and owns the
  HTTP-specific tenant context.
- Inventory uses only `nShop.Core.IntegrationEvent` from the shared kernel (8 `using` directives, all for that
  namespace).

**Catalog is organized by technical role rather than by layer.**

- The domain project `nShop.Catalog.Abstractions` holds aggregates, domain events, **integration events, an
  Elasticsearch document, a query handler, and response DTOs**. It references MediatR, AutoMapper, and
  FluentValidation (`Apis/Catalog/nShop.Catalog.Abstractions/nShop.Catalog.Abstractions.csproj`).
- Domain events implement MediatR's `INotification`
  (`Apis/Catalog/nShop.Catalog.Abstractions/DomainEvents/ICatalogEvent.cs:3`), yet nothing publishes them through
  MediatR. The consumer wraps them in `EventNotification`
  (`Infrastructure/nShop.Infrastructure.KafkaPullService/KafkaPullServiceWorker.cs:308`). The marker couples the domain
  assembly to a library it does not need.
- Command handlers live in the API project, one file per use case, with the command, handler, response, and validator
  together (`Apis/Catalog/nShop.Catalog.Api/Handlers/Commands/CreateCategoryCommandHandler.cs:5-66`). This is a
  vertical-slice layout with no separate application layer.

**Cross-cutting coupling (KL-30):** both client libraries reference their web API projects, so a client consumer
transitively depends on ASP.NET Core hosting code. Catalog's client DTO project references the domain project.

**Shared kernel (`nShop.Core`):** event-sourcing seedwork (`IAggregate`, `IEventRepository`, `DomainEvent`), the
integration-event contract, projection metadata and the revision classifier, and `Result`. It is biased toward
Catalog: Inventory needs only the integration-event part. A shared kernel should be small and stable, because every
change forces both contexts to move together.

### 2.3 Fit: domain forces vs architectural choice

| Force | Catalog | Inventory |
| --- | --- | --- |
| Read/write ratio | Read-heavy, search-heavy → separate read models pay off | Balanced; reads are point lookups → no CQRS needed |
| Consistency need | Browsing tolerates staleness | Reservations must never oversell → strong consistency |
| Contention | Low per product (few concurrent editors) → optimistic concurrency fits | High per SKU at checkout → pessimistic locking avoids retry storms |
| History/audit | Product change history is useful; new read models can be built by replay | The movements table already provides an append-only ledger (`StockMovement` is immutable, Topic 09 §2.2) |
| Schema evolution | Events are persisted contracts (KL-05) → a high cost | EF migrations; schema changes are routine |

**Assessment:**

- **Inventory's choice is well matched.** Event-sourcing inventory would mean hot per-SKU streams under optimistic
  concurrency, so retries would cluster exactly at peak load. The relational model with ordered locks keeps the
  invariant (available ≥ 0) inside one transaction, and the immutable movements table delivers most of the audit
  value of event sourcing.
- **Catalog's CQRS is well matched; its event sourcing is defensible but expensive.** CQRS read models fit search and
  browsing. Event sourcing adds replayability and history, but it brings costs the repository visibly pays:
  persisted-type-name fragility (KL-05, KL-41), two event contracts, a relay with its own ordering and parking issues
  (KL-17, KL-39), and projections that must be idempotent and ordered (KL-11, KL-13). A state-based Catalog with an
  outbox (Inventory's pattern) feeding the same read models would remove the relay and the persisted-event contract
  while keeping CQRS. What it would lose is full history and replay to build new read models.
  **Unverified:** whether product-history or audit requirements exist (open question 8).

### 2.4 Where complexity actually landed

Counting the verified limitations by context is a rough proxy for where the architecture created risk:

| Area | KLs (H = high) |
| --- | --- |
| Catalog write side | KL-01–10, 41–44 |
| Catalog projection pipeline and runtime | KL-11 (H), 12, 13 (H), 14–17, 18 (H), 19, 20, 32–36, 39, 40 |
| Inventory | KL-21–25, 31, 37, 38, 45 (KL-47, filed under Platform, is also Inventory-specific) |
| Platform | KL-26–31, 46–48 |

Every high-severity item is in Catalog's asynchronous projection path. This is not proof that event-sourced CQRS is
worse. It shows that **asynchronous read models are where correctness work concentrates**: idempotency, ordering,
partial failure, and composition (Topic 01). Inventory's equivalent risk sits in one place (the outbox) and was
engineered carefully (Topic 05).

### 2.5 Testability

Inventory's pure domain is unit-tested directly (`StockBalanceTests`, `StockReservationTests`, …), and its
infrastructure is tested against real PostgreSQL with failure injection. Catalog's aggregates have no unit tests, and
its projection path is tested mostly with fakes (Topic 11 §2.7). Layering made Inventory **easy** to test.
Event-sourced aggregates are, in principle, *even easier* to test (given events → when command → then events), but
the repository does not exploit that.

### 2.6 Context boundaries and integration

There are no project references between the contexts, no runtime calls (KL-27), and no in-repository consumers of
either topic. The boundary is clean, but it is untested as an integration: nobody consumes `catalog` or
`inventory.events` here, so contract compatibility (key choice, payload shape, ordering) has no in-repository
consumer to keep it honest. **Inference:** the natural first integration is Inventory consuming product or variant
lifecycle events, or an order service consuming both. That consumer would immediately encounter KL-17 (relay
ordering) and KL-21 (Inventory's key = type name).

---

## 3. Problems each style solves

| Style | Solves | Introduces |
| --- | --- | --- |
| Event sourcing | Lost history; dual writes on publish; rebuilding new read models | Persisted event contracts; replay cost; projection correctness |
| CQRS (asynchronous read models) | Read scaling; search; model-per-query | Eventual consistency; projection pipeline operations |
| Layered/Clean | Isolated domain logic; swappable infrastructure; testability | Indirection; mapping code |
| Outbox | Atomic state + event | A relay process; at-least-once delivery |

## 4. Repository implementation / 5. Important source-code references

| Concern | Source |
| --- | --- |
| Project references | `*.csproj`; [AI repository-map](../ai/repository-map.md#project-reference-graph) |
| Catalog use-case file layout | `Apis/Catalog/nShop.Catalog.Api/Handlers/Commands/*.cs` |
| Catalog domain + contracts | `Apis/Catalog/nShop.Catalog.Abstractions/{Aggregates,DomainEvents,IntegrationEvents,Elasticsearch,QueryHandlers,Responses}` |
| Inventory layers | `Apis/Inventory/nShop.Inventory.{Domain,Application,Infrastructure,Api}` |
| Shared kernel | `nShop.Core/` |

## 6. Step-by-step flow: one business change in each style

```mermaid
sequenceDiagram
    participant U as Client
    participant C as Catalog
    participant I as Inventory

    U->>C: UpdateProduct
    C->>C: Load event stream
    C->>C: Fold events to rebuild state
    C->>C: Execute command
    C->>C: Append with expected revision
    Note over C: Changes committed to EventStoreDB
    Note over C: Read models remain stale until relay, Kafka, SyncService and projections complete

    U->>I: ReserveStock
    I->>I: BEGIN
    I->>I: Acquire locks
    I->>I: Read stock balance
    I->>I: Mutate inventory state
    I->>I: Insert movement and outbox message
    I->>I: COMMIT
    Note over I: Changes committed to PostgreSQL
    Note over I: Transactional reads reflect committed state
    Note over I: Integration event published asynchronously
```

## 7. Design patterns and principles

Bounded context; shared kernel; dependency inversion (ports and adapters); vertical slices; CQRS; event sourcing;
transactional outbox; anti-corruption layer (absent: no cross-context translation exists yet).

## 8. Architectural decisions and trade-offs

| Decision | Benefit | Cost | Reversibility |
| --- | --- | --- | --- |
| Catalog event sourcing | History, replay, no dual write | KL-05/41 contract fragility; relay | **Low**: events are persisted |
| Catalog CQRS with three stores | Search, fast reads | Five data stores to run; Redis unused | Medium |
| Inventory relational + locks | Strong invariants under contention | Lock waits; no timeouts (Topic 06) | High |
| One `nShop.Core` for both | Reuse | Inventory depends on ES-oriented seedwork | High |
| Clients reference API projects (KL-30) | Generated stubs in one place | Hosting dependencies leak to consumers | High |

## 9. What the implementation does well

- Each context's persistence model matches its dominant force: contention and invariants (Inventory); reads and
  search (Catalog).
- Inventory demonstrates clean dependency direction with a zero-dependency domain.
- The contexts are genuinely decoupled: no shared database, no project references, no synchronous calls.
- Both contexts avoid the dual-write problem, by different means (an event-store relay vs an outbox).

## 10. What could be improved

| # | Issue | Option | Confidence |
| --- | --- | --- | --- |
| 10.1 | Catalog domain project mixes concerns and depends on MediatR/AutoMapper/FluentValidation | Move integration events, ES documents, query handlers, and DTOs out; drop the `INotification` marker | High |
| 10.2 | Domain events double as the projection contract | Project from dedicated projection events, or version domain events explicitly with upcasters | Medium |
| 10.3 | Shared kernel biased to event sourcing | Split `nShop.Core` into `IntegrationEvents` and `EventSourcing` packages | Medium |
| 10.4 | KL-30 client → API references | Extract a contracts (proto) project | High |
| 10.5 | Redis read model unused (KL-34) | Remove it or start reading from it | Medium |

## 11. Failure scenarios across styles

| Failure | Catalog outcome | Inventory outcome |
| --- | --- | --- |
| Broker down | Writes succeed; reads go stale; relay parks after ~5 min (KL-39) | Writes succeed; events delayed; quarantine after 10 attempts (KL-38) |
| Read-store down | Reads fail; projections dead-letter after 3 attempts (KL-33) | n/a (same database) |
| Database down | Writes fail (EventStoreDB) | Everything fails; gauges freeze (KL-47) |
| Bug in event handling | Silent divergence of read models (KL-11) | n/a (no projections) |

## 12. Alternative designs

| Context | Alternative | When it would be better |
| --- | --- | --- |
| Catalog | State-based (EF or a document store) + outbox + the same read models | If history and replay are not requirements |
| Catalog | Single document store with search indexing via CDC | Small catalogs; fewer moving parts |
| Inventory | Event-sourced per-SKU streams | When the audit trail must be *the* source of truth and contention is low |
| Inventory | Reservation ledger with optimistic concurrency + retry | Moderate contention; simpler locking |
| Both | Modular monolith (one process, two modules) | Small teams; the contexts do not call each other yet anyway |

## 13. Real-world engineering lessons

1. Choose the architecture per bounded context, driven by its dominant force.
2. Event sourcing is a *persistence* decision with long-term contract costs. CQRS can be adopted without it.
3. Asynchronous read models move correctness work into projections; budget for it.
4. Keep shared kernels small; they are coupling by design.
5. The dependency rule pays off first in testability.

## 14. Cross-topic connections

Every earlier topic supplies evidence: T01 (projections), T02 (relay), T03 (consumer), T04 (ES), T05 (outbox), T06
(concurrency), T07 (idempotency), T09 (security), T10 (operations), T11 (testability). Topic 12 turns the comparison
into a prioritized debt list.

## 15. Practical exercises

| # | Exercise | Location |
| --- | --- | --- |
| 1 | Draw Catalog as a state-based design with an outbox; list which KLs disappear and which remain | KL table §2.4 |
| 2 | Sketch Inventory as event-sourced per-SKU streams; simulate checkout contention on paper | Topic 06 |
| 3 | Refactor plan: split `nShop.Catalog.Abstractions` into domain and contracts without changing persisted type names | `Catalog.Abstractions`; KL-05 |
| 4 | Design the first cross-context consumer and its anti-corruption layer | `inventory.events`, `catalog` |

## 16. Self-assessment questions

<details><summary>1. Why does pessimistic locking suit Inventory better than optimistic concurrency?</summary>Contention concentrates on hot SKUs at checkout; optimistic retries would spike exactly when load peaks, while locks serialize cheaply inside one database.</details>
<details><summary>2. What does Catalog lose if it drops event sourcing but keeps CQRS?</summary>Full change history and the ability to rebuild new read models by replaying the stream.</details>
<details><summary>3. Why is the INotification marker on domain events a design smell?</summary>It couples the domain to MediatR without being used; the consumer wraps events in EventNotification.</details>
<details><summary>4. Why are all high-severity KLs in Catalog's projection path?</summary>Asynchronous read models concentrate idempotency, ordering, partial-failure, and composition concerns.</details>

## 17. Further reading

- Eric Evans, *Domain-Driven Design* (bounded context, shared kernel, anti-corruption layer)
- Greg Young, "CQRS Documents"; Martin Fowler, "CQRS" and "Event Sourcing" (bliki)
- Robert C. Martin, "The Clean Architecture"; Alistair Cockburn, "Hexagonal Architecture"
- Jimmy Bogard, "Vertical Slice Architecture"
- Udi Dahan, "Clarified CQRS"
