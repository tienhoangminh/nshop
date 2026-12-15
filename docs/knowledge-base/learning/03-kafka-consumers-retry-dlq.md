# Topic 03: Kafka Consumers, Retry, and Dead-Letter Handling

> **Topic:** Building a reliable Kafka consumer by hand · **Difficulty:** Advanced · **Estimated study time:** 3–4 hours
> **Components:** `Infrastructure/nShop.Infrastructure.KafkaPullService/*`, `Apis/Catalog/nShop.Catalog.SyncService/Program.cs`, `CatalogProjectionFailureClassifier.cs`
> **Last verified:** 2026-12-14 (Batch 1 prerequisite/status clarification 2026-12-15) · **Status:** Verified for source review and recorded test/harness evidence in the 2026-12-14 Phase 3 session (22 worker tests in 56/56 SyncService tests; harness `topic-03-consumer` 4/4; librdkafka 2.15.0 consumer defaults consulted). No real broker was used in that session. This is not learner mastery or production readiness.
> **Related:** [Topic 01](./01-projection-idempotency-ordering-consistency.md) (what the handlers do with the messages; read §2.7 first) · [Topic 02](./02-reliable-event-relay.md) (the producer side) · [AI: catalog-projection](../ai/services/catalog-projection.md) · [Learning index](./README.md)

This topic is about the **consumer mechanics**: the poll loop, offsets, rebalancing, retry, DLQ, and hosting. What the
handlers do with each message, and the resulting read-model guarantees, are covered in Topic 01 and are not repeated
here.

---

## 1. Learning objectives

1. Explain consumer groups, partition assignment, committed offsets ("the next offset to read"), and what each implies
   for at-least-once delivery.
2. Read a consumer configuration and tell which guarantees come from explicit settings and which from library defaults.
3. Analyze **commit placement**: before processing, after processing, and after a confirmed DLQ write.
4. Reason about **rebalances**: eager revocation, commits after revocation, prefetch, and `max.poll.interval.ms`.
5. Compare **blocking inline retry**, **retry topics**, and **pause/resume**. Explain head-of-line blocking and its cost.
6. Design a DLQ that preserves enough context to replay safely.
7. Recognize hosting pitfalls of blocking APIs inside `BackgroundService` (new **KL-40**, runtime-confirmed).

**Mandatory prerequisites:** [Topic 01 §2.2, §2.4, and §2.7](./01-projection-idempotency-ordering-consistency.md); Kafka basics (topics, partitions, consumer groups, offsets); .NET `BackgroundService`.

**Recommended background:** event-relay producer behavior (`Topic 02`) and basic librdkafka configuration knowledge. The
Kafka fundamentals are external background, not taught in full by this repository-specific topic.

---

## 2. Fundamental concepts (tied to the repository)

### 2.1 Consumer groups and offsets

- A **group** (`Kafka:GroupId`, default `catalog-api-consumer`) shares the partitions of a topic. Each partition is
  assigned to exactly one member at a time.
- A **committed offset** is the position the group will resume from. The worker commits `offset + 1` for exactly the
  partition of the processed message, synchronously:
  `consumer.Commit([new TopicPartitionOffset(tp, offset + 1)])`
  (`Infrastructure/nShop.Infrastructure.KafkaPullService/KafkaPullServiceWorker.cs:267-279`).
- With `EnableAutoCommit=false` and `EnableAutoOffsetStore=false` (`:47-54`), nothing is committed implicitly. Only the
  two explicit commit sites (after success, and after a confirmed DLQ write: `:184`, `:195`) advance progress. This is
  the **commit-after-effect** placement that gives at-least-once delivery (Topic 01 §2.2).
- `AutoOffsetReset=Earliest` applies only when the group has **no committed offset**: a brand-new group, or offsets
  that expired. Such a group replays the topic's whole retained history. Retention is not defined in the repository.

### 2.2 Effective configuration: explicit vs default

| Setting | Value | Source |
| --- | --- | --- |
| `enable.auto.commit` | false | Explicit (`:52`) |
| `enable.auto.offset.store` | false | Explicit (`:53`) |
| `auto.offset.reset` | earliest | Explicit (`:51`); the librdkafka default would be `largest` |
| `max.poll.interval.ms` | **300 000** | Default (External, librdkafka 2.15.0) |
| `session.timeout.ms` / `heartbeat.interval.ms` | 45 000 / 3 000 | Default (External) |
| `partition.assignment.strategy` | `range,roundrobin` (eager) | Default (External) |
| `group.protocol` | classic | Default (External) |
| `queued.max.messages.kbytes` | 65 536 (prefetch) | Default (External) |
| `isolation.level` | read_committed | Default (External); irrelevant, because nothing produces transactionally |
| DLQ producer | `acks=all`, idempotence | Explicit (`:32-37`) |

Runtime-confirmed (C2): the worker sets only the first three, and the loaded native library is librdkafka 2.15.0.

### 2.3 The poll loop and head-of-line blocking

```mermaid
flowchart TD
  A[Consume blocking] --> B{message?}
  B -- no --> A
  B -- yes --> C[attempt 1..N: ProcessMessageAsync]
  C -- success --> D[Commit offset+1] --> A
  C -- failure --> E{Permanent or attempts exhausted?}
  E -- no --> F[Task.Delay backoff] --> C
  E -- yes --> G[Produce DLQ envelope, await delivery report]
  G -- ok --> D
  G -- fail --> H[throw → Close consumer → wait 1 s → new consumer, re-join]
```

Evidence: `KafkaPullServiceWorker.cs:82-108` (loop), `:110-198` (attempts), `:200-265` (DLQ), `:30-80` (reconnect).
Test-confirmed:
- `Unresolved_failure_does_not_consume_a_later_message_before_dlq_confirmation`
- `Retry_exhaustion_publishes_preserving_dlq_envelope_before_commit`
- `Dlq_failure_leaves_source_offset_uncommitted_and_reconnects`

These are in `Tests/nShop.Catalog.SyncService.Tests/KafkaPullService/KafkaPullServiceWorkerTests.cs`.

One consumer handles **all** of its assigned partitions **one message at a time**. A message that is retrying blocks
not only its own partition but every other partition assigned to that consumer (Observed: a single loop, no
per-partition workers). This is the cost of the strongest simple ordering guarantee.

### 2.4 Retry budget and classification

- `MaxProcessingAttempts` counts total attempts, including the first (default 3, validated to the range 1..100).
- The delay is `min(initial · 2^(n-1), max)`, which gives 250 ms, then 500 ms, capped at 5 000 ms
  (`KafkaPullServiceWorker.cs:281-285`; `KafkaPullServiceExtensions.cs` validation).
- Classification is pluggable (`ClassifyException`). Only `Permanent` changes behavior: it means "no retry".
  `Retryable` and `Unclassified` behave identically (Topic 01 KL-33).
- The default classifier (`KafkaFailureCategory.cs:10-24`) and Catalog's classifier both treat `InvalidDataException`
  and `JsonException` as Permanent.

### 2.5 Rebalancing (Inference from Kafka semantics + Observed absence of handlers)

| Fact | Evidence |
| --- | --- |
| No `SetPartitionsRevokedHandler` or `SetPartitionsAssignedHandler` is registered | `KafkaPullServiceWorker.cs:25-28` builds with a plain `ConsumerBuilder` |
| The classic protocol with `range,roundrobin` is **eager**: every membership change revokes all partitions from all members | External |
| If processing (including retries and the DLQ write) exceeds `max.poll.interval.ms` (300 s), the member is evicted while still working | External |
| After revocation, `Commit` for the old partition fails, the exception escapes the loop, the consumer is closed, and after 1 s a **new** consumer re-joins, which triggers another rebalance | Observed loop (`:54-75`); Test-confirmed: `Commit_failure_stops_the_consumer_without_processing_another_message`. The exact Confluent exception is External/Unverified. |
| Prefetched messages for revoked partitions are discarded; the new owner reads from the last commit | External |

Outcome: rebalances cause **redelivery**, never loss. Every handler side effect between the last commit and the
revocation can be applied twice, possibly by two members at once if the old member is still inside a handler. That
overlap is exactly what Topic 01's idempotency analysis must absorb.

### 2.6 Type resolution as a security boundary

The event type comes from the `event-type` header (or the key). `GetEventType` resolves it through `Type.GetType`, then
the `LoadEventType` delegate, then an assembly scan. It then **rejects any type that fails `IsSupportedEventType`
before deserializing** (`KafkaPullServiceWorker.cs:344-363`). Catalog restricts the types to `ICatalogEvent` and
`IIntegrationEvent` (`Apis/Catalog/nShop.Catalog.SyncService/Program.cs:16-18`). This whitelist-after-resolution
prevents deserialization of arbitrary types named by a message (Observed). There is no resolution cache, and the
assembly scan runs only for names the faster paths miss (Inference: a minor cost).

### 2.7 Hosting: a blocking API inside `BackgroundService` (new KL-40)

`BackgroundService.StartAsync` runs `ExecuteAsync` **synchronously until its first incomplete `await`**. The worker
reaches `consumer.Consume(cancellationToken)`, a blocking call, before any such `await` (`:30-50` → `:82-95`). When the
topic is idle, the following was Runtime-confirmed:

- **C1:** `StartAsync` does not return while `Consume` waits.
- **C1c:** in a real generic Host, `host.StartAsync()` stays blocked and **`ApplicationStarted` is never raised**.
  `StopApplication()` still unblocks it, because the Host links `ApplicationStopping` into the start token.
- **C1b:** calling `StopAsync` directly while `StartAsync` is still blocked does **not** cancel `Consume`.
  `BackgroundService._executeTask` is still null, so `StopAsync` returns immediately. This matters for tests and
  custom hosts.

Consequences (Inference):

- Hosted services registered *after* the worker do not start until a message arrives.
- Anything waiting for `ApplicationStarted` (readiness signals, some libraries) waits indefinitely on an idle topic.

The standard fix is `await Task.Yield()` (or `Task.Run`) at the top of `ExecuteAsync`.

---

## 3. Problems the design solves

| Problem | Mechanism |
| --- | --- |
| No loss on crash | Manual commit after effect or DLQ |
| Ordered processing per partition | A single sequential loop, inline retry |
| Poison messages must not block forever | Bounded attempts + DLQ |
| Failing DLQ must not lose the message | The source offset stays uncommitted; reconnect |
| Arbitrary type deserialization | Whitelist delegate |
| Reusability | Generic worker with delegates for type loading, support checks, and classification |

---

## 4. Repository implementation

| Concern | Source |
| --- | --- |
| Options and validation (`ValidateOnStart`; attempts 1–100; topic ≠ DLQ topic; backoff bounds) | `Infrastructure/nShop.Infrastructure.KafkaPullService/KafkaPullServiceWorkerOptions.cs`, `KafkaPullServiceExtensions.cs` |
| Worker: reconnect loop, poll, attempts, DLQ, commit, decode | `KafkaPullServiceWorker.cs:30-401` |
| Failure categories and default classifier | `KafkaFailureCategory.cs` |
| Catalog wiring (topic, group, DLQ, retry configuration, classifier, type delegates) | `Apis/Catalog/nShop.Catalog.SyncService/Program.cs:5-23`; `appsettings.json` |
| Dispatch | MediatR `EventNotification` → `TaskWhenAllPublisher` (Topic 01 §2.8) |

---

## 5. Important source references

- Consumer configuration: `KafkaPullServiceWorker.cs:47-54`. DLQ producer configuration: `:32-37`.
- Poll loop: `:82-108`. Attempt loop and classification: `:120-172`. Retry decision: `:146`.
- DLQ then commit: `:174-185`. Success commit: `:195`. Commit implementation: `:267-279`.
- DLQ envelope record: `KafkaPullServiceWorker.cs:384-401`. Header parsing: `:311-342`. Type resolution: `:344-363`.

---

## 6. Execution flows

### 6.1 Transient failure, then success

Attempt 1 throws a `MongoConnectionException` (Retryable). The worker waits 250 ms, attempt 2 succeeds, and it commits
`o+1`. Test-confirmed: `Transient_failure_retries_and_commits_only_after_processing_succeeds`.

### 6.2 Poison message

The `event-type` header is unknown, which raises `InvalidDataException` (Permanent). Attempt 1 fails, the envelope goes
to `catalog-projection-dlq`, the worker awaits the delivery report, and then commits.
Test-confirmed: `Unsupported_type_or_malformed_payload_goes_directly_to_dlq`.

### 6.3 Rebalance during retry (Inference)

```mermaid
sequenceDiagram
  participant A as Member A (processing offset o)
  participant G as Group coordinator
  participant B as Member B
  A->>A: attempt 1 fails, backoff, attempt 2 slow...
  B->>G: JoinGroup (scale-out or restart)
  G-->>A: revoke all (eager)
  G-->>B: assign partition p (from committed o)
  B->>B: process offset o (duplicate, concurrent with A)
  A->>G: Commit(o+1) → fails (not owner)
  A->>A: exception → Close → 1 s → re-join (another rebalance)
```

---

## 7. Design patterns and principles

| Pattern | Where |
| --- | --- |
| Polling consumer, manual acknowledgement | `Consume` + explicit `Commit` |
| Retry with exponential backoff | `GetRetryDelay` |
| Dead Letter Channel with a full envelope | `PublishToDlqAsync` |
| Strategy via delegates (classification, type loading) | Options |
| Supervisor loop (restart the consumer on failure) | `ExecuteAsync` |
| Testability seams (consumer and producer factories) | Constructor parameters |

---

## 8. Architectural decisions and trade-offs

| Decision | Trade-off |
| --- | --- |
| Synchronous commit per message | The simplest correct progress tracking. Costs one broker round trip per message (Inference; not measured). Batching commits would trade more redelivery for higher throughput. |
| Inline (blocking) retry | Preserves order. Blocks all of the member's partitions during backoff (head-of-line blocking). |
| One consumer per process | Scale by adding processes, up to the partition count (not defined in the repository) |
| No rebalance handlers | Simpler; rebalances cost redelivery and a restart (§2.5) |
| DLQ instead of pause on outage | The partition keeps moving, but outages become DLQ records (KL-33) |
| Restart the whole consumer on any loop exception | Robust, but every restart re-joins and causes another rebalance |

---

## 9. What the implementation does well

1. **Correct commit placement**, with the DLQ written before the commit. The edge cases are tested: cancellation during
   dispatch, during backoff, and during the DLQ write; DLQ failure; commit failure. Most hand-written consumers miss
   these.
2. **No implicit progress.** Auto-commit and auto-offset-store are disabled together.
3. **A rich DLQ envelope** (Topic 01 §9.6) and a DLQ producer with `acks=all` plus idempotence.
4. **A type whitelist before deserialization.**
5. **A generic, delegate-configured worker**, with 22 broker-free tests.

---

## 10. What could be improved

| # | Issue | Evidence | Improvement | Confidence |
| --- | --- | --- | --- | --- |
| 10.1 | **KL-40:** blocking `Consume` before the first `await` blocks host startup on an idle topic | Runtime-confirmed C1, C1b, C1c | `await Task.Yield();` at the start of `ExecuteAsync` | High |
| 10.2 | Outages dead-letter valid messages (KL-33) | Topic 01 §10.6 | Pause the partition and retry without bound for `Retryable` failures | High |
| 10.3 | No rebalance handling | §2.5 | Use a cooperative-sticky assignment; add a revoked handler that stops in-flight work and skips its commit | Medium (Inference) |
| 10.4 | Head-of-line blocking across partitions | §2.3 | Per-partition processing loops, or retry topics for non-ordered workloads | Medium |
| 10.5 | No lag, retry, or DLQ metrics | grep: no meter in the worker | Add counters for attempts, DLQ writes, and commit latency, plus consumer lag | High |
| 10.6 | No DLQ replay tool | Topic 01 §10.6 | A replay CLI that works per key in source-offset order | High |
| 10.7 | `max.poll.interval.ms` is left at the default while handler timeouts are unbounded by the worker | §2.2 | Bound handler time (per-attempt cancellation), or raise the interval deliberately | Medium (handler timeouts Unverified) |

---

## 11. Failure scenarios

| Scenario | Behavior | Status |
| --- | --- | --- |
| Handler throws a Permanent exception | DLQ on attempt 1, then commit | Test-confirmed |
| Handler throws a transient exception that persists | 3 attempts, then DLQ, then commit | Test-confirmed |
| DLQ produce fails | No commit; reconnect; redelivery | Test-confirmed |
| Commit fails | The consumer stops and restarts; redelivery | Test-confirmed |
| Cancellation (shutdown) mid-processing | No commit; redelivery on the next start | Test-confirmed |
| Processing exceeds 300 s | Eviction, rebalance, concurrent duplicate | Inference + External |
| Idle topic at startup | Host startup blocked; `ApplicationStarted` not raised | Runtime-confirmed (KL-40) |
| New group or expired offsets | Replays retained history (`earliest`) | Observed + External |

---

## 12. Alternative designs

| Alternative | Benefit | Cost |
| --- | --- | --- |
| **Retry topics** (`topic.retry.1`, `.retry.2`, then the DLQ) | No head-of-line blocking | Loses per-key order; more topics |
| **Pause/resume** on dependency outage | No DLQ during outages, and order is preserved | Lag accumulates; needs health detection |
| **Per-partition workers** | Isolates slow partitions | Concurrency within the process; more complex commits |
| **Batch processing + batch commit** | Throughput | Larger redelivery windows; idempotency becomes mandatory |
| **Framework (e.g. MassTransit Kafka rider, Kafka Streams)** | Built-in retry and rebalance handling | Less control; a new dependency |
| **Cooperative-sticky rebalancing** | Fewer revocations | Requires handling incremental assignment |

---

## 13. Cross-topic connections

- **Topic 01:** why redelivery is harmless or harmful depends on the handlers' idempotency.
- **Topic 02:** the producer guarantees G1–G5. This topic covers G4 (consumer processing).
- **Topic 05:** Inventory's outbox publisher is a "consumer" of a table and faces the same choice. It also counts
  attempts (KL-38).
- **Topic 10:** the missing metrics.

---

## 14. Real-world engineering lessons

1. Commit placement *is* the delivery guarantee: before processing gives at-most-once, after gives at-least-once.
2. Disabling auto-commit is not enough when auto-offset-store is on. nShop disables both.
3. Rebalances are routine events. Design for duplicate concurrent processing.
4. Blocking calls inside `ExecuteAsync` must start after a yield.
5. Read your library's defaults (`max.poll.interval.ms`, the assignment strategy). They are part of your design.

---

## 15. Practical exercises

| # | Exercise | Location | Outcome |
| --- | --- | --- | --- |
| 1 | Run the Topic 03 harness; explain C1b vs C1c | `tools/verification/topic-03-consumer` | You understand `BackgroundService` start and stop semantics |
| 2 | Add `await Task.Yield()` on a scratch branch and re-run C1 | `KafkaPullServiceWorker.cs:30` | C1 flips to "StartAsync returns" |
| 3 | With Docker, run two SyncService instances on a 2-partition topic; kill one mid-retry and count duplicate deliveries | `Program.cs` | Measured redelivery under rebalance |
| 4 | Design a retry-topic variant that keeps per-key order. Hint: it cannot do so in general; why? | §12 | An argument about order vs non-blocking retry |
| 5 | Write a DLQ replay tool that reads envelopes and republishes per key in offset order | `KafkaPullServiceWorker.cs:384-401` | A tool with safety checks |
| 6 | Compute the worst-case time from first attempt to DLQ commit, as a function of handler timeout T | §2.4 | `3T + 0.75 s + DLQ RTT`; compare with 300 s |

---

## 16. Self-assessment questions

<details><summary>1. What does a committed offset of 42 mean?</summary>The group resumes at offset 42; offsets up to 41 are done.</details>
<details><summary>2. Why disable both auto-commit and auto-offset-store?</summary>With auto-store on, a later explicit or auto commit could include offsets of messages not yet processed. nShop commits explicit offsets only.</details>
<details><summary>3. What happens if processing takes 6 minutes?</summary>The member exceeds max.poll.interval.ms (300 s), is evicted, and another member reprocesses from the last commit while the first may still be running.</details>
<details><summary>4. Why is inline retry a cross-partition problem here?</summary>One loop serves every assigned partition, so a backoff blocks them all.</details>
<details><summary>5. Why does an idle SyncService never raise ApplicationStarted?</summary>ExecuteAsync blocks in Consume before its first await, so BackgroundService.StartAsync never returns (KL-40).</details>
<details><summary>6. How does the worker prevent deserialization of arbitrary types named in headers?</summary>It checks the resolved type against IsSupportedEventType before deserializing.</details>

---

## 17. Further reading

- librdkafka v2.15.0 `CONFIGURATION.md` (consumer section)
- Confluent .NET client documentation: `IConsumer.Consume`, rebalance handlers, cooperative-sticky assignment
- Microsoft docs: "Background tasks with hosted services in ASP.NET Core" (the `ExecuteAsync` start semantics). Not re-read in this session; the behavior here is Runtime-confirmed by C1–C1c.
- Uber Engineering, "Building Reliable Reprocessing and Dead Letter Queues with Apache Kafka" (retry topics)
