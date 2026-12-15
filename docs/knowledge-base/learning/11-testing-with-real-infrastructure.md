# Topic 11: Testing with Real Infrastructure

> **Topic:** How nShop's tests produce evidence, what they prove, and what they cannot · **Difficulty:** Intermediate · **Estimated study time:** 2 hours
> **Components:** `Tests/*` (6 projects), Testcontainers fixtures, `DispatchProxy` fakes, verification harnesses under `docs/knowledge-base/tools/verification`
> **Last verified:** 2026-12-14 (Batch 1 test-count/status correction 2026-12-15) · **Status:** Verified for source/test-inventory review. Historical 2026-12-14 Phase 3 session: all non-Docker suites executed (**188 executions, all passing**); Docker suites inspected but not run in that session. Latest accepted A4 closure record (2026-12-15, commit `503bd05`): Inventory UnitTests 184/184 and IntegrationTests 162/162 including Docker/Testcontainers; historical A4-4B run 145/145. Batch 1 did not execute tests. Not learner mastery or production readiness.
> **Related:** [AI build-test-run](../ai/build-test-run.md) (commands) · [Topic 01 §2.11](./01-projection-idempotency-ordering-consistency.md) (KL-35) · [Topic 09 §2.2](./09-multitenancy-and-security.md#22-inventory-defense-in-depth) (test auth scheme) · [Learning index](./README.md)

---

## 1. Learning objectives

1. Classify each test suite by the **kind of evidence** it produces: logic, contract, integration with a real
   dependency, or concurrency.
2. Explain when a fake is sufficient and when only real infrastructure can answer the question (locks, transactions,
   unique indexes, broker semantics).
3. Recognize nShop's strongest techniques: database-trigger failure injection, start-gated concurrency, and
   in-process hosting with replaced authentication.
4. Identify tests that pass for the wrong reason, coverage that is missing, and fidelity gaps (image versions, unused
   containers).
5. Know when to write a throwaway verification harness instead of a test.

**Mandatory prerequisites:** none formal beyond practical .NET/xUnit/test experience.

**Recommended background:** [Topic 01](./01-projection-idempotency-ordering-consistency.md) (projection/evidence traps),
[Topic 09](./09-multitenancy-and-security.md) (test authentication), and Docker/Testcontainers basics.

---

## 2. Fundamental concepts

### 2.1 Inventory of suites

The **current source counts** below are static inventory values, not new execution results. The execution column
preserves the historical 2026-12-14 Phase 3 session and the later accepted A4 closure record separately.

| Project | Current source attributes / cases | Dependencies | Recorded execution evidence | Kind of evidence |
| --- | --- | --- | --- | --- |
| `nShop.Inventory.UnitTests` | 154 attributes / 184 cases | None (in-memory repositories via `InventoryApplicationTestContext`) | 2026-12-14 historical: **58/58**; latest accepted A4 closure (2026-12-15, commit `503bd05`): **184/184**; Batch 1 not rerun | Domain invariants, handler logic, fingerprint canonicalization |
| `nShop.Inventory.IntegrationTests` | 142 attributes / 162 cases (7 classes use `PostgreSqlCollection`; 3 non-DB classes have no collection) | PostgreSQL `postgres:16-alpine` (Testcontainers) for DB classes | 2026-12-14 historical: not run (Docker unavailable); A4-4B historical (commit `aeb0c340`): 145/145; latest accepted A4 closure (commit `503bd05`): **162/162** including Docker/Testcontainers; Batch 1 not rerun | Transactions, locks, `SKIP LOCKED`, leases, tenant isolation, gRPC host |
| `nShop.Catalog.SyncService.Tests` | 47 attributes / 56 cases | None (`DispatchProxy` fakes for `IConsumer`, `IProducer`, `IMediator`, `IMongoClient`, `IDistributedCache`) | 2026-12-14 historical: **56/56** | Consumer retry/DLQ/commit logic, classifiers |
| `nShop.Catalog.IntegrationTests` | 40 attributes / 53 cases total: 33 attributes / 46 cases non-Docker (including `CategoryDataIntegrityTests` 4); 7 Docker/KurrentDB cases | 7 tests need KurrentDB `kurrentplatform/kurrentdb:25.1`; the rest use fakes | 2026-12-14 historical: **42/42** non-Docker + `CategoryDataIntegrityTests` **4/4**; 7 Docker/KurrentDB cases not run in that session | Relay decisions, gRPC mapping, DI registration, ES repository behavior |
| `nShop.Catalog.MongoDb.IntegrationTests` | 11 attributes / 11 cases | MongoDB `mongo:7.0` | Not run in recorded 2026-12-14 Phase 3 evidence | Root-creation idempotency and revision classification |
| `nShop.Security.Abstractions.Tests` | 24 attributes / 28 cases | None | 2026-12-14 historical: **28/28** | Value-object invariants; execution contexts used by Inventory authorization |

The historical **188** non-Docker total is `58 + 56 + 42 + 4 + 28 = 188` from the 2026-12-14 Phase 3 session; it
excludes verification harnesses and Docker suites and is not the current source total. The later accepted A4 closure
record for Inventory (`184/184` UnitTests and `162/162` IntegrationTests including Docker/Testcontainers) is separate
from those historical 2026-12-14 numbers; Batch 1 did not rerun any tests. See [Topic 09](./09-multitenancy-and-security.md).

**Correction to the AI KB (Observed):** `Testcontainers.Kafka` and `Testcontainers.MongoDb` are referenced by
`Tests/nShop.Catalog.IntegrationTests/nShop.Catalog.IntegrationTests.csproj`, but no test builds those containers.
**No test anywhere runs against a real Kafka broker.** The relay integration test uses real KurrentDB plus a capturing
fake producer (`Tests/nShop.Catalog.IntegrationTests/Relay/PersistentSubscriptionRelayIntegrationTests.cs:40-41`).

### 2.2 What only real infrastructure can prove

| Question | Fake sufficient? | Why |
| --- | --- | --- |
| Does the handler return `IdempotencyConflict` when the fingerprint differs? | Yes | Pure logic |
| Do two concurrent same-key requests commit exactly once? | **No** | Depends on advisory locks and transaction isolation |
| Does `FOR UPDATE SKIP LOCKED` let two publishers claim disjoint rows? | **No** | Database semantics |
| Is the business change rolled back when the outbox insert fails? | **No** | Transaction atomicity |
| Does the relay ack only after `ProduceAsync` completes? | Yes (fake producer with a gate) | Ordering of calls in our code |
| Does Kafka preserve per-key order under producer retries? | **No**, and no test does this | Broker and client semantics; nShop relies on vendor documentation |
| Does the expected-version append reject a stale writer? | **No** | EventStoreDB semantics (`Tests/nShop.Catalog.IntegrationTests/EventStoreDB/EventStoreDBTests.cs:351`) |

nShop puts this boundary in the right place for PostgreSQL, EventStoreDB, and MongoDB root creation. For Kafka, the
boundary is "our code calls the client correctly"; broker behavior is trusted, not tested.

### 2.3 Technique: failure injection with database triggers

Inventory integration tests create a PL/pgSQL trigger that raises on `INSERT` into a chosen table, run the production
handler, then drop the trigger in `finally`
(`Tests/nShop.Inventory.IntegrationTests/OutboxPublisherTests.cs:30-63`). Variants target the outbox insert, the
outbox acknowledgement update (`:608-620`), the reservation insert, the receipt movement, and the transfer movement
(`Tests/nShop.Inventory.IntegrationTests/StockOperationTests.cs:123-131`, `:523-531`).

**Why it is excellent:** the failure happens **inside the real transaction at the real statement**, so the test proves
atomicity (the balance change is rolled back with the outbox insert) without mocking EF Core. A fake repository
throwing an exception would prove only that the handler propagates exceptions.

**Why it is safe here:** triggers are DDL on shared tables in one shared container. The database/trigger integration
classes are in the single `PostgreSQL` xUnit collection
(`Tests/nShop.Inventory.IntegrationTests/PostgreSqlFixture.cs:39-43`), and tests within a collection run sequentially.
`HttpInventoryTenantContextTests`, `TestAuthorityPolicyTests`, and `TestPermissionResolverTests` have no collection
attribute and no database/trigger dependency. Parallelizing the trigger/DB classes would make triggers leak into
unrelated tests.

### 2.4 Technique: start-gated concurrency

`RunConcurrently` waits until both operations are ready, releases them together through a `TaskCompletionSource`, and
bounds the run with timeouts (`Tests/nShop.Inventory.IntegrationTests/StockReservationWorkflowTests.cs:578-602`).
Concurrent claims use `Task.WhenAll` (`Tests/nShop.Inventory.IntegrationTests/OutboxPublisherTests.cs:316`).

**Limits (Inference):** a start gate maximizes the *chance* of overlap but does not *force* a particular interleaving at
the lock. If someone removed a lock, the test could still pass on a given run. These are probabilistic tests, which is
standard. Deterministic alternatives are holding a lock in a separate connection (`pg_advisory_lock` or
`SELECT … FOR UPDATE` in a test transaction) while the code under test runs, and then asserting that it blocks.

### 2.5 Technique: in-process hosts with substituted edges

- **Inventory gRPC:** `WebApplicationFactory<Program>` with the real pipeline and real PostgreSQL. The fake-auth
  suite removes the outbox background service and replaces authentication with a header-driven scheme
  (`Tests/nShop.Inventory.IntegrationTests/InventoryGrpcTests.cs`); this does not prove JWT validation. The separate
  `RealJwtInventoryGrpcTests` keep the real JwtBearer default scheme and a local HTTPS OIDC issuer, covering signed
  token validation, actor/tenant claim parsing, operation permissions, startup policy, and side-effect prevention
  (Topic 09 §2.2).
- **SyncService worker:** the real `KafkaPullServiceWorker` with `DispatchProxy` fakes and `TaskCompletionSource`
  gates to observe commit-after-dispatch ordering
  (`Tests/nShop.Catalog.SyncService.Tests/KafkaPullService/KafkaPullServiceWorkerTests.cs:75-76`, `:764-830`).
- **Catalog gRPC mapping:** the real `CatalogApi` with a recording `IMediator` proxy
  (`Tests/nShop.Catalog.IntegrationTests/Grpc/CatalogApiMappingTests.cs:429-454`). This tests request and response
  translation and status mapping in isolation.

`DispatchProxy` replaces a mocking library: the repository has no Moq or NSubstitute. It is verbose but explicit, and
the knowledge-base harnesses reuse the pattern.

### 2.6 Tests that pass for the wrong reason, and tests that pin defects

| Case | What happens | Ref |
| --- | --- | --- |
| `Mongo_failure_propagates_from_the_read_model_handler` | Fails metadata validation before reaching the failing Mongo proxy | KL-35 (runtime-confirmed in Topic 01) |
| `Unsupported_rpcs_remain_unimplemented` | Asserts `Unimplemented`; pins KL-01 as expected behavior | KL-01 |
| Inventory fake-auth gRPC tests | Pass with a header test scheme; they do not prove JWT validation. `RealJwtInventoryGrpcTests` separately cover the real JwtBearer pipeline | Topic 09 |

**Lesson:** a test that asserts an error is not evidence that the *intended* error path ran. Assert on the specific
exception, error code, or side effect.

### 2.7 Coverage gaps that matter (Observed)

| Gap | Consequence |
| --- | --- |
| No test sends `ProductUpdatedEvent` through any projection handler (grep finds no `ProductUpdatedEvent` in `Tests/`) | KL-11 (product updates never reach Mongo) went undetected |
| No Catalog aggregate unit tests (`Product`, `Category` are exercised only via Docker ES tests and `CategoryDataIntegrityTests`) | Invariant gaps (KL-07) and non-idempotent commands (KL-43) are untested |
| No real-broker Kafka tests | Ordering, idempotent-producer behavior, and rebalance semantics rest on vendor documentation |
| No end-to-end pipeline test (API → ESDB → relay → Kafka → SyncService → stores) | Composition failures like KL-18 are invisible to tests |
| Mongo integration tests cover only root creation (11 tests) | Update, variant, and dimension handlers are tested only with fakes (KL-13, KL-15, KL-36) |
| Elasticsearch and Redis handlers are tested only with proxies | Store-specific behavior is unverified |

### 2.8 Fidelity: does the test environment match production?

| Dependency | Tests | AppHost | Risk |
| --- | --- | --- | --- |
| Event store | KurrentDB 25.1 | EventStoreDB `23.10.1-jammy` | Behavior differences between major versions (for example, persistent-subscription defaults) are untested against the version actually run |
| PostgreSQL | `postgres:16-alpine` | Aspire `AddPostgres` default image (**Unverified** tag) | Usually low for the SQL in use |
| MongoDB | `mongo:7.0` | Aspire `AddMongoDB` default (**Unverified** tag) | Low |

### 2.9 Verification harnesses: when a test is the wrong tool

The knowledge base adds four isolated harnesses (Topics 01, 03, 05, 10) that run production code in-process to
**confirm or refute a specific claim** (for example, KL-11 and frozen gauges). They differ from tests:

| | Test | Harness |
| --- | --- | --- |
| Purpose | Guard intended behavior | Produce evidence about actual behavior, including defects |
| Asserts | What *should* happen | What *does* happen (a defect is "CONFIRMED") |
| Lifetime | Permanent, in CI | Disposable, documented |
| Modifies production code | No | No |

A confirmed defect should graduate into a failing test once the fix starts.

---

## 3. Problems solved / 4. Implementation / 5. References

| Concern | Source |
| --- | --- |
| PostgreSQL fixture and collection | `Tests/nShop.Inventory.IntegrationTests/PostgreSqlFixture.cs` |
| Trigger injection | `Tests/nShop.Inventory.IntegrationTests/OutboxPublisherTests.cs:30-63` |
| Concurrency gate | `Tests/nShop.Inventory.IntegrationTests/StockReservationWorkflowTests.cs:578-602` |
| gRPC host + test auth | `Tests/nShop.Inventory.IntegrationTests/InventoryGrpcTests.cs:449-525` |
| Consumer fakes | `Tests/nShop.Catalog.SyncService.Tests/KafkaPullService/KafkaPullServiceWorkerTests.cs:764-1010` |
| Mongo root creation | `Tests/nShop.Catalog.MongoDb.IntegrationTests/MongoDbRootCreationTests.cs` |
| ES relay with real KurrentDB | `Tests/nShop.Catalog.IntegrationTests/Relay/PersistentSubscriptionRelayIntegrationTests.cs` |

## 6. Step-by-step flow: an atomicity test

```mermaid
sequenceDiagram
    participant T as Test
    participant DB as PostgreSQL (container)
    participant H as ReceiveStockCommandHandler (production)

    T->>DB: CREATE TRIGGER BEFORE INSERT ON outbox_messages
    Note over T,DB: Trigger raises an exception

    T->>H: Handle(Receive 5)

    H->>DB: BEGIN
    H->>DB: Acquire advisory locks
    H->>DB: Upsert stock balance
    H->>DB: INSERT stock movement
    H->>DB: INSERT outbox message

    DB-->>H: Trigger raises exception
    Note over H,DB: Transaction rolled back

    H-->>T: DbUpdateException

    T->>DB: DROP TRIGGER
    Note over T,DB: Cleanup in finally block

    T->>DB: SELECT stock balances
    DB-->>T: No persisted balance changes
    Note over T,DB: Atomicity verified
```

## 7. Design patterns and principles

The test pyramid (and its "honeycomb" variant for services); fakes vs mocks vs real dependencies; fault injection at
the lowest layer; shared fixtures with isolation by data (random tenant IDs); arrange-act-assert with explicit gates
for concurrency.

## 8. Architectural decisions and trade-offs

| Decision | Benefit | Cost |
| --- | --- | --- |
| One PostgreSQL container per collection, sequential tests | Fast; DDL injection is safe | No parallelism; shared-state leaks if cleanup fails |
| Data isolation by random tenant IDs | No truncation between tests | The tenant-agnostic outbox needs explicit cleanup (`ClearOutbox`) |
| `DispatchProxy` instead of a mocking library | No dependency; explicit behavior | Verbose; reflection-based dispatch |
| Fake producer for the relay integration test | No Kafka container; deterministic | Broker semantics untested |

## 9. What the implementation does well

- Inventory's integration suite is exemplary: real database, real transactions, failure injection at the statement
  level, concurrency tests, and cross-tenant matrices.
- Consumer tests make asynchronous ordering observable with `TaskCompletionSource` gates instead of sleeps.
- Tests document intent with descriptive names (`ReceiveStock_RollsBackBusinessChangesWhenOutboxInsertFails`).

## 10. What could be improved

| # | Issue | Option | Confidence |
| --- | --- | --- | --- |
| 10.1 | KL-11 path untested | A Mongo integration test that applies create, then update, and asserts the update | High |
| 10.2 | No Catalog aggregate unit tests | Given/when/then event tests per command | High |
| 10.3 | Unused Kafka/Mongo container packages; no broker tests | Use them (ordering under retries, DLQ round trip), or remove the references | Medium |
| 10.4 | Image-version mismatch for the event store | Pin the test image to the AppHost version, or test both | Medium |
| 10.5 | Probabilistic lock tests | Add a deterministic "holder connection" test for the critical locks | Medium |
| 10.6 | KL-35 | Use a valid stream ID so the failing proxy is reached | High |
| 10.7 | No CI | A pipeline that runs the Docker suites | High |

## 11. Failure scenarios and edge cases (of the test suite itself)

| Scenario | Effect |
| --- | --- |
| Docker unavailable | Integration suites fail to start; only the 2026-12-14 Phase 3 historical 188 non-Docker executions remain (later A4 closure evidence is recorded separately) |
| A test crashes between `CREATE TRIGGER` and `finally` (process kill) | The trigger persists in the shared container for the rest of the run |
| Someone enables parallel collections for Inventory | Triggers and outbox clears interfere across tests |
| Machine NuGet source mapping | NU1100 on restore; use the isolated `nuget.config` ([AI build-test-run](../ai/build-test-run.md)) |

## 12. Alternative designs

| Alternative | Gain | Cost |
| --- | --- | --- |
| Respawn or transaction-rollback-per-test | Cleaner isolation | Incompatible with tests that need committed data seen by other connections |
| Toxiproxy (network faults) | Realistic timeouts and partitions | Another container |
| Contract tests (consumer-driven) for Kafka payloads | Protects external consumers (KL-27) | Requires known consumers |
| Property-based tests for fingerprints and quantities | Broader input coverage | Learning curve |

## 13. Real-world engineering lessons

1. Put the fake/real boundary exactly where your code's assumptions about the dependency start.
2. Inject faults at the lowest layer that preserves the semantics you are testing.
3. Assert the specific failure, not just "an exception was thrown".
4. Concurrency tests are probabilistic unless you control the interleaving.
5. Untested composition (who starts what) fails silently in local environments.

## 14. Cross-topic connections

Topic 01 (KL-11/KL-35), Topic 05 (outbox tests), Topic 06 (lock tests), Topic 09 (test authentication), Topic 10
(metric tests), Topic 12 (test debt).

## 15. Practical exercises

| # | Exercise | Location |
| --- | --- | --- |
| 1 | Write the missing KL-11 integration test (it should fail today) | `Tests/nShop.Catalog.MongoDb.IntegrationTests` |
| 2 | Replace one `RunConcurrently` test with a deterministic lock-holder test | `StockReservationWorkflowTests.cs` |
| 3 | Fix KL-35 and confirm that the test now reaches the Mongo proxy | `KafkaPullServiceWorkerTests.cs` |
| 4 | Add a Kafka Testcontainers test that checks per-key order with `enable.idempotence=true` under injected retries | `Tests/nShop.Catalog.IntegrationTests` |
| 5 | Write given/when/then tests for `Product` (publish twice, duplicate dimension) | new test class |

## 16. Self-assessment questions

<details><summary>1. Why are trigger-based failures better evidence than a throwing fake repository?</summary>They fail inside the real transaction, proving rollback semantics rather than exception propagation.</details>
<details><summary>2. What makes the triggers safe in a shared container?</summary>All Inventory integration tests run sequentially in one xUnit collection.</details>
<details><summary>3. Which guarantees in nShop rest only on vendor documentation?</summary>Kafka broker and client behavior (ordering under retries, acks durability, rebalances), since no test uses a real broker.</details>
<details><summary>4. Why did KL-11 escape?</summary>No test sends a ProductUpdatedEvent through a projection handler.</details>
<details><summary>5. When should you write a harness instead of a test?</summary>When you need evidence about actual (possibly defective) behavior without changing the suite's contract.</details>

## 17. Further reading

- Testcontainers for .NET documentation
- Martin Fowler: "Mocks Aren't Stubs"; "TestPyramid"
- Spotify Engineering: "Testing of Microservices" (the honeycomb)
- xUnit documentation: shared context (class and collection fixtures)
