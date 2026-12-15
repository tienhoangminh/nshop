# Topic 12: Technical Debt and Trade-offs — Prioritizing the Known Limitations

> **Topic:** Turning 48 verified limitations into a defensible, ordered plan · **Difficulty:** Expert · **Estimated study time:** 2–3 hours
> **Components:** All. The source of truth is [AI known-limitations](../ai/known-limitations.md) (KL-01…KL-48).
> **Last verified:** 2026-12-14 (Batch 1 prerequisite/status clarification 2026-12-15) · **Status:** Verified as a synthesis for source/evidence review. Every KL's evidence level is taken from its `Basis` column (reconciled with current/ historical verification notes in the topic index where applicable); classifications were re-checked against code where doubtful; effort sizes are **Inference** (relative S/M/L, no time estimates). This synthesis is not learner mastery or a production-readiness assessment.
> **Related:** [Topic 08](./08-architecture-styles-compared.md) (where complexity landed) · [AI change-impact-guide](../ai/change-impact-guide.md) · [Learning index](./README.md)

---

## 1. Learning objectives

1. Separate **defects**, **latent defects**, **risks**, **design trade-offs**, and **documented scope**. Only the first
   three are debt to pay down.
2. Prioritize with an explicit model: impact × likelihood × evidence, against cost and **interest rate** (how fast the
   fix gets more expensive).
3. Find dependency order between fixes, for example "fix projection idempotency before replaying history".
4. Recognize decisions that should be **accepted and documented** rather than "fixed".
5. Present a debt plan that a staff engineer could defend to both engineers and product owners.

**Mandatory prerequisites:** [Topic 01](./01-projection-idempotency-ordering-consistency.md), [Topic 02](./02-reliable-event-relay.md), [Topic 05](./05-transactional-outbox.md), and [Topic 08](./08-architecture-styles-compared.md).

**Recommended background:** the remaining applied topics (03, 04, 06, 07, 09, 10, 11), especially Topic 11 for test-evidence limits and Topic 09 for the Production authorization blockers cited here.

---

## 2. Fundamental concepts

### 2.1 Classification before prioritization

| Class | Meaning | Examples |
| --- | --- | --- |
| **Defect (product)** | Wrong data or behavior on a reachable path today | KL-11, KL-15 (every redelivered variant/dimension event) |
| **Defect (operability)** | The product data is right, but an operator signal is wrong on a reachable path | KL-47 (gauges freeze during a PostgreSQL outage) |
| **Defect (test quality)** | A test passes for the wrong reason; product behavior is not wrong, but a regression in it would go unnoticed | KL-35 |
| **Composition gap** | Each part works; the way they are wired is incomplete. Severity depends on an open question | KL-18 (a defect *if* Aspire is the intended run model: open question 1 in [PROGRESS](../PROGRESS.md#open-questions)) |
| **Latent defect** | Wrong behavior on a path nothing reaches yet | KL-16 (no command emits delete), KL-42 (no caller passes a version), KL-25 (unused overload), KL-41 (reached only after a rename, KL-05) |
| **Risk** | Correct today; wrong under a plausible condition (outage, retry, scale, a new consumer) | KL-04, KL-13, KL-17, KL-21, KL-24, KL-33, KL-38, KL-39, KL-43 |
| **Design trade-off** | A deliberate choice with known costs | KL-05 (CLR names as event types), KL-19 (sequential consumer), Inventory's pessimistic locking |
| **Documented scope** | Intentionally not done, and written down | KL-23 (`ConcurrencyStrategy.md` scopes events to the receive and reservation lifecycle) |

A debt list that mixes these classes leads to bad prioritization. Trade-offs need **documentation and guardrails**;
defects need **fixes**.

**Severity is not class.** The registry's `Sev` column grades *impact if it happens* (H = incorrect data). The class
grades *whether it is happening now*. KL-13 is Sev **H** (stale events can overwrite newer read-model state) but a
**Risk**, because it needs a trigger: a redelivery interleaved with a newer event, or relay reordering (KL-17). The
trigger is a common failure, not a rare one, which is why KL-13 still sits in Tier 1. KL-47 is Sev M but a defect: it
happens every time PostgreSQL is unreachable, yet no data is wrong.

### 2.2 The prioritization model

For each item:

- **Impact** (H/M/L): data correctness > security > availability > operability > maintainability.
- **Likelihood:** does it happen on the happy path, on common failures (retries, restarts), or only on rare
  combinations?
- **Evidence:** Runtime Verified (an in-process harness or an executed test; state its scope: a harness with fakes is
  not an integration test) > Statically Verified (`Observed`) > Vendor Documented (`External`) > Inferred. A
  Docker test that asserts a behavior but was not run here is **static** evidence about the test, not runtime
  evidence. Low evidence calls for *verification first*, not a fix.
- **Cost** (S/M/L, Inference): code size, contract changes, data migration, coordination.
- **Interest rate:** does the cost of fixing grow over time? It grows when data accumulates, when contracts gain
  consumers, or when persisted formats multiply.

**Priority ≈ (impact × likelihood × evidence) ÷ cost, adjusted upward for high interest.**

### 2.3 The interest-rate lens

| Item | Why the fix gets more expensive | Rate |
| --- | --- | --- |
| KL-21 Inventory key = type name | Changing the key is free while there are no consumers (KL-27); after consumers exist, it is a coordinated contract change | **High** (cheap now) |
| KL-05 persisted CLR names | Every new event type and every stored event extends the contract; renaming later needs an explicit name map or upcasters | **High** (governance now) |
| KL-06 event inheritance | Nothing persisted depends on it (§3, Accept table), so the interest is in **code**: every new `is ProductCreatedEvent` check is another place that must order types correctly | Medium |
| KL-37 no retention | Tables grow; a later cleanup is a large one-off operation | Medium |
| KL-13 no revision guards | Bad read-model state accumulates, **but** Catalog can rebuild projections by replay, because EventStoreDB is the source of truth | **Low**: event sourcing caps this interest |
| KL-43 non-idempotent creates | Duplicate aggregates accumulate and need manual merge | Medium |
| KL-28 version drift | Upgrades get bigger the longer they wait | Medium |

**Insight:** event sourcing makes read-model defects *recoverable*. Fix the projection code, then replay (governed by
[CATALOG-RELAY-OPERATIONS.md](../../../Apis/Catalog/CATALOG-RELAY-OPERATIONS.md)). Inventory has no derived read
models to rebuild: its queries read the same tables its commands write in one transaction
(`Apis/Inventory/nShop.Inventory.Application/Handlers/ReceiveStockCommandHandler.cs:38`), so there is nothing to drift.
The flip side is that a bug that writes a wrong balance is not recoverable by replay. The closest substitute is the
`stock_movements` ledger: every on-hand change writes a movement (Receive, Adjust, Return, Transfer, Fulfill), so
on-hand quantities could in principle be reconciled from it (**Inferred**; no reconciliation tool exists, and
reservations are not movements).

### 2.4 Fix dependencies

```mermaid
flowchart LR
  K11[KL-11 type-check order] --> RP[Replay projections]
  K15[KL-15 ModifiedCount=0 is success] --> RP
  K13[KL-13 revision guards everywhere] --> RP
  K36[KL-36 missing-root policy] --> RP
  K18[KL-18 start SyncService in AppHost] --> E2E[End-to-end test]
  K13 --> K17ok[KL-17 reordering becomes harmless for projections]
  K39[KL-39 timeout alignment] --> K17ok
  K41[KL-41 fail fast on unknown events] --> K05[KL-05 event-name governance]
  K21[KL-21 key = entity ID] --> C[First external consumer]
  K43[KL-43 client-supplied IDs] --> C2[Safe client retries]
```

- **Replay is only safe after the projections are idempotent.** Replaying today would re-trigger KL-11 and KL-15 and
  dead-letter the same events again.
- **KL-17 (relay reordering) is best neutralized on the consumer side (KL-13).** Per-key ordering cannot be fully
  guaranteed by the relay with the current client semantics (Topic 02), so projections must tolerate reordering
  anyway.

---

## 3. The prioritized backlog

### Tier 0: confirmed defects with small fixes (do first)

| KL | Problem | Evidence | Fix (cost) |
| --- | --- | --- | --- |
| KL-11 (H) | Product updates never reach MongoDB | Runtime-confirmed | Check `ProductUpdatedEvent` before `ProductCreatedEvent` (S); then replay |
| KL-18 (H) | SyncService not started by the AppHost | Observed | Add the project with its references (S) |
| KL-15 | Redeliveries and no-op updates dead-lettered | Runtime-confirmed path | Treat `MatchedCount == 1 && ModifiedCount == 0` as success (S) |
| KL-39 | Valid events parked after ~5 min of broker outage | Observed + External | Set `message.timeout.ms` below the subscription `messageTimeout`, or raise the latter (S, configuration) |
| KL-47 | Outbox gauges freeze during DB failures | Runtime-confirmed | Export a last-refresh timestamp; refresh in `finally` (S) |
| KL-35 | A test passes for the wrong reason | Runtime-confirmed | Use a valid stream ID (S) |
| KL-04 | New `EventStoreClient` per resolution | Observed | Register the client as a singleton (S) |
| KL-41 | Unknown events silently skipped while `Version` advances | Observed | Throw (or log and fail) on unresolved types (S) |

### Tier 1: high-impact risks needing design work

| KL | Problem | Fix (cost) | Notes |
| --- | --- | --- | --- |
| KL-13 (H) + KL-14, KL-36, KL-33 | Projections are not revision-guarded; partial failures diverge; outages dead-letter valid messages | Advance `ProjectionRevision` on every write, filter by `revision < incoming`; per-store idempotency; pause or back off on `Retryable` instead of dead-lettering (M–L) | Unlocks safe replay |
| KL-21 | No per-entity ordering for Inventory events | Key by reservation or SKU ID (S code; contract change) | **Do before the first consumer** |
| KL-43 | Catalog writes not retry-safe | Client-supplied IDs + `NoStream` (M; API change) | Pair with KL-02 status mapping |
| KL-03 + KL-44 | No auth or tenancy in Catalog; unvalidated references | Mirror Inventory's tenancy model (L) | Blocked on open question 3 (gateway?) |
| KL-31 | No runtime migration | A migration job or startup migration in development (S–M) | Deployment-model dependent |
| KL-38 + KL-24 | Terminal quarantine; lease shorter than the producer timeout | A requeue tool; lease ≥ `message.timeout.ms` + margin, or renewal (S–M) | Operability |
| KL-48 + KL-26 | Health is dependency- and progress-blind; Development-only | Readiness and progress checks on an internal port (M) | |

### Tier 2: structural and maintainability

KL-46 (tracing and pipeline metrics, M–L), KL-19 (consumer concurrency, M–L), KL-37 (retention, S–M), KL-02 (error
mapping, S–M), KL-28 (central package management, M), KL-30 (contracts project, S–M), KL-10 and remaining unused
parts of KL-29 (delete dead code, S), KL-07 (aggregate guards, S), KL-20 (state mapping, S), KL-40 (start `Consume` on
a background thread, S), KL-32 (aggregate exceptions, S). **A4-4B update:** KL-45 operation authorization is
implemented for Development/IntegrationTest; Production activation remains blocked by AD-07/AD-11/AD-14/AD-15.
Deferred capabilities AD-12/AD-13 (resource-level authorization and service-to-tenant registry) limit workflows
requiring ownership/assignment or service-to-tenant mapping; AD-10 (`TenantSystemExecutionContext`) is needed only for
tenant-scoped system workflows.

### Accept, document, or guard (not debt to pay)

| KL | Why accept | Guardrail |
| --- | --- | --- |
| KL-05 | CLR names as event types are a valid, simple choice | A rule (already in `.github/copilot-instructions.md`) + an explicit type-name map before any rename |
| KL-06 | Changing the inheritance is itself a persisted-contract change | The ordering rule (most-derived first) + an analyzer or test that sends every event type through every handler |
| KL-23 | Documented scope | Revisit when a ledger consumer appears |
| KL-22 | The effect is idempotent; only the response differs | Document "already released" semantics for clients |
| KL-12 | Updates still reach Elasticsearch through the create branch (a full re-index); the dead `UpdateAsync` branch matters only if partial updates are intended | Remove or reorder the branch together with the KL-11 fix |
| KL-16, KL-42, KL-25 | Latent | Remove or fix when the path becomes reachable; add a test first |
| KL-34 | Redis is written but never read | Decide: delete the Redis projection, or design its read path |
| KL-01, KL-08, KL-09 | Product scope (unimplemented RPCs, search quality, startup event) | Product decisions |
| KL-27 | No consumers exist yet | A contract test when the first one appears |

---

## 4. Repository implementation / 5. Important source-code references

All evidence is in the KL table's `Evidence` column; this topic adds no new code claims. Runtime evidence lives in
[`tools/verification`](../tools/verification/) (Topics 01, 03, 05, and 10).

## 6. Step-by-step: a projection-correctness program (Tier 0 → Tier 1)

```mermaid
sequenceDiagram
    participant Dev as Team
    participant Code as SyncService
    participant Ops as Operations

    Dev->>Code: Fix KL-11 and KL-15
    Note over Dev,Code: Add tests from Topic 11 exercises

    Dev->>Code: Implement KL-13 revision guards
    Dev->>Code: Define KL-36 missing-root policy
    Dev->>Code: Implement KL-33 backpressure for Retryable failures

    Ops->>Ops: Create new projection subscription group
    Note over Ops: Start from beginning
    Note over Ops: Follow CATALOG-RELAY-OPERATIONS.md

    Ops->>Code: Replay events into fresh read models
    Ops->>Ops: Compare projection results
    Ops->>Ops: Switch reads to rebuilt models

    Note over Code: Expected outcome after fixes and successful replay
    Note over Code: Read models converge despite duplicates and reordering
    Note over Code: KL-17 ordering risk mitigated by revision guards
```

## 7. Design patterns and principles

The technical-debt quadrant (deliberate/inadvertent × prudent/reckless); the cost of delay; reversible vs
irreversible decisions ("one-way doors"); fitness functions (tests or analyzers that guard a trade-off, for example
"every event type goes through every handler").

## 8. Architectural decisions and trade-offs (re-examined)

| Decision | Verdict |
| --- | --- |
| Event sourcing for Catalog | Defensible; its main debt (persisted names) needs governance, and its main benefit (replay) is the recovery path for projection bugs |
| Three read stores | Mongo and ES are justified by reads and search; Redis is unjustified today (KL-34) |
| Pessimistic locking in Inventory | Correct for the domain; add lock and statement timeouts (Topic 06) |
| Polling outbox | Appropriate at this scale (Topic 05); CDC is not needed yet |
| Aspire service defaults | A good baseline; production readiness needs KL-26/46/48 |

## 9. What the codebase does well (for balance)

- Inventory's outbox, idempotency, locking, and tenancy are carefully engineered and well tested (Topics 05–07, 09).
- The relay acknowledges only after the broker confirms, and parks poison events instead of blocking (Topic 02).
- The consumer has bounded retries, a DLQ with full context, and commit-after-processing (Topic 03).
- Operational rationale is written next to the code (`CATALOG-RELAY-OPERATIONS.md`, `ConcurrencyStrategy.md`).
- Root-creation idempotency in Mongo is designed and tested against a real database (Topic 01).

## 10. What could be improved (in the debt process itself)

| # | Issue | Option |
| --- | --- | --- |
| 10.1 | No CI, so regressions in fixed KLs can return silently | CI running all suites, including Docker |
| 10.2 | Several risks rest on Inference or External evidence | Verify first (Docker tests; broker-outage experiments for KL-39 and KL-24) |
| 10.3 | Trade-offs lack fitness functions | Tests or analyzers for the event-order rule, the lock order, and the tenant source |

## 11. Failure scenarios if debt is left unpaid

| Scenario | KLs involved | Outcome |
| --- | --- | --- |
| First production deployment with Aspire defaults | KL-18, KL-31, KL-26 | Empty read models; no Inventory schema; no probes |
| 10-minute Kafka outage | KL-39, KL-38, KL-24, KL-33 | Catalog events parked; Inventory messages quarantined after 10 attempts; duplicates across replicas |
| Client retries on timeouts | KL-43, KL-22 | Duplicate products; ambiguous release results |
| First external consumer of `inventory.events` | KL-21, KL-27 | Cannot rely on per-reservation ordering |
| Event class renamed during refactoring | KL-05, KL-41 | Aggregates load silently wrong; relay parks; projections fail |

## 12. Alternative strategies for paying debt

| Strategy | Fit here |
| --- | --- |
| Big-bang rewrite (for example, drop event sourcing) | Poor: most debt is local and fixable |
| Strangler per subsystem (new projection path beside the old one, then switch) | **Good** for SyncService (replay into new stores) |
| Debt sprints | Acceptable for Tier 0 |
| Continuous ("leave it better") | Good for Tier 2 |

## 13. Real-world engineering lessons

1. Classify before you prioritize; trade-offs are not bugs.
2. Weight by evidence: verify Inference-level risks before investing.
3. Pay high-interest debt first, even if its impact is moderate today (KL-21 before consumers exist).
4. Know your recovery paths; event sourcing turned projection bugs into recoverable incidents.
5. Order fixes by dependency: replay comes after idempotency.

## 14. Cross-topic connections

Every topic contributes KLs: T01 (11–16, 32–36), T02 (17, 39), T03 (19, 33, 40), T04 (5, 6, 41, 42), T05 (21–25, 37,
38), T06 (lock timeouts), T07 (22, 43), T08 (30), T09 (3, 44, 45), T10 (26, 46–48), T11 (35).

## 15. Practical exercises

| # | Exercise |
| --- | --- |
| 1 | Re-score five KLs with your own impact, likelihood, and cost; compare your order with §3 and justify the differences |
| 2 | Write the "first deployment" checklist that eliminates every Tier 0 and the deployment items in Tier 1 |
| 3 | Design the fitness function for KL-06: a test that sends every `ICatalogEvent` type through every sync handler |
| 4 | Plan the KL-21 key change, including how a future consumer would migrate |
| 5 | Write the replay runbook step that verifies read-model parity before switching reads |

## 16. Self-assessment questions

<details><summary>1. Why is KL-13 rated high impact but low interest?</summary>Read models can be rebuilt from the event store after the fix, so accumulated damage is recoverable.</details>
<details><summary>2. Why fix KL-21 now although nothing consumes the topic?</summary>Its cost is lowest before consumers exist; afterwards it is a coordinated contract change.</details>
<details><summary>3. Why is KL-06 "accept and guard" rather than "fix"?</summary>Changing the inheritance alters persisted contracts; a check-order rule plus a fitness test is cheaper and safer.</details>
<details><summary>4. What must happen before replaying projections?</summary>KL-11, KL-15, and KL-13 (and ideally KL-36) must be fixed so that replay converges instead of dead-lettering.</details>

## 17. Further reading

- Martin Fowler: "Technical Debt Quadrant"
- Ward Cunningham: the original debt metaphor (OOPSLA 1992 experience report)
- Donald Reinertsen, *The Principles of Product Development Flow* (cost of delay)
- Neal Ford et al., *Building Evolutionary Architectures* (fitness functions)
