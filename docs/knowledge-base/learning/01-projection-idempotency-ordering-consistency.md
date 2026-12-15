# Topic 01: Projection Idempotency, Ordering, and Consistency

> **Topic:** CQRS read-model projection under at-least-once delivery · **Difficulty:** Advanced (some sections are Expert) · **Estimated study time:** 4–6 hours including exercises
> **Components:** `nShop.Catalog.Api/Publishing` (projection relay), `nShop.Infrastructure.KafkaPullService`, `nShop.Catalog.SyncService*`, `nShop.Core/Projection*`
> **Last verified:** 2026-12-14 (Batch 1 status/prerequisite clarification 2026-12-15) · **Status:** Verified for source review and in-process harness evidence in the 2026-12-14 Phase 3 session; no real MongoDB, Elasticsearch, Redis, Kafka, or EventStoreDB was exercised and Docker-only tests were not run in that session. This is not learner mastery or production readiness.
> **Related:** [AI: catalog-projection](../ai/services/catalog-projection.md) · [AI: catalog-relay](../ai/services/catalog-relay.md) · [AI: known-limitations](../ai/known-limitations.md) · [Topic 02](./02-reliable-event-relay.md) (authoritative for relay internals) · [Topic 03](./03-kafka-consumers-retry-dlq.md) (authoritative for consumer mechanics) · [Learning index](./README.md)

This topic is authoritative for **what the projection handlers do** under duplicates, reordering, gaps, and partial
failure, and for revision guards. Relay ack/retry/park internals are summarized here only as far as they create
duplicates or reordering; consumer poll/commit/rebalance mechanics likewise.

## How to read the evidence labels

| Label | Meaning |
| --- | --- |
| **Observed** | Read directly in the source at the cited `path:line`. |
| **Runtime-confirmed (Sx)** | Reproduced by running production code in the verification harness [`tools/verification/topic-01-projection`](../tools/verification/topic-01-projection/Program.cs). Only the Kafka client, the MongoDB driver results, and the network stores are faked. `Sx` is the scenario ID. |
| **Test-confirmed** | Asserted by an existing repository test that actually ran and passed (`nShop.Catalog.SyncService.Tests`: 56/56 passed on 2026-12-14, non-Docker/fake scope). Execution date/scope matter; see [index evidence semantics](./README.md#evidence-labels-authoritative-definition). |
| **External** | Behavior of a third-party product, taken from vendor documentation. Not tested here. |
| **Inference** | Reasoned from code plus external semantics. Not reproduced. |
| **Unverified** | Plausible, but not supported by evidence gathered here. |
| **Test-asserted (Docker, not run)** | An existing Docker/Testcontainers test asserts it, but the test was **not executed** here. Static evidence about the test only. |

Runtime-confirmed and Test-confirmed both describe evidence from an executed run, but at different scopes (in-process
harness with documented fakes vs executed test); neither proves real-infrastructure behavior by itself. Observed =
source-read evidence; External = vendor-documented; Inference = reasoned but not demonstrated. Document status is
separate from learner mastery; see [index status/evidence semantics](./README.md#status-and-evidence-semantics).

Harness results from the 2026-12-14 run: 15/15 scenarios confirmed. Re-run them with
`dotnet restore --configfile nuget.config; dotnet run --no-restore` inside the harness folder.

---

## 1. Learning objectives

After this topic you should be able to:

1. Explain why a CQRS read model built from an event log must assume **duplicates, gaps, and reordering**, and name
   where each comes from in this repository.
2. Classify write operations by idempotency (absolute set, set union, relative, insert) and predict how each one
   behaves when an event is redelivered.
3. Explain how a **per-aggregate stream revision** turns a projection into an optimistic-concurrency problem, and why
   this repository applies that idea only halfway.
4. Trace an event from an EventStoreDB append to three read models. Identify the **three independent checkpoints**
   and what a crash between each pair causes.
5. Tell **poison messages** apart from **dependency outages**, and explain why one retry and dead-letter policy cannot
   serve both well.
6. Reason about **partial failure across several sinks** that share one consumer offset.
7. Diagnose a real dispatch defect (KL-11) caused by event-class inheritance, and generalize the lesson.
8. Evaluate alternative designs (revision-guarded writes, per-sink consumer groups, catch-up subscriptions with atomic
   checkpoints, an inbox table) by cost and benefit.

**Mandatory prerequisites:**

- Basic Kafka: topics, partitions, consumer groups, offsets.
- Event-sourcing basics: streams and revisions ([Topic 04](./04-event-sourcing-and-cqrs.md); overview in [AI: catalog-write](../ai/services/catalog-write.md)).
- C# `async`/`await` and `Task.WhenAll`.
- MongoDB update operators.

**Recommended background:** basic EventStoreDB persistent-subscription and Kafka consumer mechanics (covered in
Topics 02 and 03 after this topic's delivery/ordering concepts).

---

## 2. Fundamental concepts (each one tied to the repository)

### 2.1 A projection is a function of an ordered event history

A read model is `state = fold(apply, initial, events)`. That equation holds only if every event is applied
**exactly once** and **in order**. Real pipelines guarantee neither. A robust projection therefore has to make `apply`
produce the correct state even when its input is the true history with some events duplicated, delayed, or missing
(for example, after a dead-letter).

In nShop, the write model is EventStoreDB. Each aggregate has its own stream, and revisions start at 0. The read models
are MongoDB documents, an Elasticsearch index, and Redis keys. `nShop.Catalog.SyncService` builds them from the Kafka
topic `catalog-projection` ([AI: catalog-projection](../ai/services/catalog-projection.md)).

### 2.2 Delivery semantics

| Semantics | Meaning | How you get it |
| --- | --- | --- |
| At-most-once | No duplicates, but messages can be lost | Commit or acknowledge **before** processing |
| At-least-once | Nothing is lost, but duplicates are possible | Commit or acknowledge **after** processing |
| "Effectively once" | Each event's **effect** is applied once | At-least-once **plus** an idempotent `apply`, or an atomic "apply + checkpoint" |

nShop chooses **at-least-once on every hop** (Observed):

- The relay acknowledges EventStoreDB only after Kafka confirms delivery
  (`Apis/Catalog/nShop.Catalog.Api/Publishing/ProjectionEventRelayHandler.cs:131-137`).
- The consumer commits the Kafka offset only after every handler succeeds, or after the dead-letter write is confirmed
  (`Infrastructure/nShop.Infrastructure.KafkaPullService/KafkaPullServiceWorker.cs:174-196`).

Exactly-once **delivery** to the handlers is therefore not provided on either hop. Kafka transactions would not change
that, because the effects land in MongoDB, Elasticsearch, and Redis, outside any Kafka transaction. Correctness rests
on an idempotent (and, for reordering, revision-guarded) `apply`. §6.3 examines that event type by event type.

**Where duplicates come from in this repository** (relay windows D1–D3 are summarized; [Topic 02](./02-reliable-event-relay.md)
§2.5 is authoritative for them):

| Source | Mechanism | Evidence |
| --- | --- | --- |
| D1: Relay restart before the EventStoreDB checkpoint | Persistent subscriptions checkpoint periodically (here `checkPointAfter` 1 s, min 1 / max 10 messages). After a restart or leader change, every event since the last checkpoint is redelivered and produced to Kafka again. The vendor notes a checkpoint is skipped while another is being written, so the window is approximate, not a hard bound. | Observed: `Apis/Catalog/nShop.Catalog.Api/Publishing/EventStorePersistentSubscriptionWorker.cs:103-117`, `EventRelayOptions.cs:31-33`. External: the EventStoreDB docs say "some events may be received multiple times". |
| D2: Crash between `ProduceAsync` and `Ack` | Kafka already holds the message. EventStoreDB redelivers the event, so it is produced again. | Observed: `ProjectionEventRelayHandler.cs:131-137` |
| D3: EventStoreDB message timeout | No acknowledgement within 30 s, so the server retries, possibly while the first produce is still pending (KL-39) | Observed: `EventRelayOptions.cs:29`. External: vendor docs |
| D4: Consumer crash, or commit failure after the handlers succeed | The offset is not committed, so the message is redelivered on restart or reassignment | Observed: `KafkaPullServiceWorker.cs:184`, `:195`, `:272`. Test-confirmed: `Processing_failure_closes_consumer_and_reconnects_same_group_before_redelivery`, `Commit_failure_stops_the_consumer_without_processing_another_message` |
| D5: Retry after one sibling handler fails | The worker retries the whole `mediator.Publish`, so all three handlers run again, including those that already succeeded | Observed: the retry loop re-invokes `ProcessMessageAsync` → `mediator.Publish` (`KafkaPullServiceWorker.cs:120-172`, `:308`). Runtime-confirmed (S6) only that `Publish` is re-invoked 3 times; S6 uses a single-handler fake mediator, so the "all three re-run" part is Observed, not runtime-confirmed. |

The Kafka producer's idempotence (`acks=all`, `EnableIdempotence = true`,
`Apis/Catalog/nShop.Catalog.Api/Bootstrapping/RegisterServicesExtensions.cs:35-39`) removes the duplicates caused by
**librdkafka's internal retries within one producer session**, and it keeps those retries from **reordering** messages
within a partition (External: librdkafka `enable.idempotence` caps `max.in.flight` at 5 and keeps "original produce
order"). With idempotence off, librdkafka's defaults (unbounded retries, up to 1 000 000 in-flight requests) could
reorder a retried batch behind a later one. (In this relay that could matter only if several produces for one stream
were in flight at once, which depends on the Unverified callback concurrency in KL-17.) Idempotence removes none of D1–D5: each of those is a **new** `ProduceAsync`
call. `CATALOG-RELAY-OPERATIONS.md` says so explicitly.

### 2.3 Idempotency comes in different classes

| Operation class | Example | Effect of applying it twice in a row | In nShop |
| --- | --- | --- | --- |
| Absolute set | `$set State = Published` | Same final state (idempotent) | MongoDB publish/unpublish and category updates; Elasticsearch `IndexAsync` (full document replace); Redis `SetAsync` |
| Set union | `$addToSet Variants: {...}` | Same state **only if the stored element is still byte-identical** (same fields, values, and field order); then the second application is a **no-op** | MongoDB variant creation and dimension addition |
| Positional set | `$set Variants.$.Price` | Same state; the second application is a no-op | MongoDB variant update and price change |
| Relative | `$inc Stock: -1` | A **different** state (not idempotent) | Not used in the projection, which is good |
| Insert | `InsertOne(_id)` | The second insert gets a duplicate-key error | MongoDB root creation, made idempotent by classification (§6.1) |

**Key insight:** the MongoDB projector uses only operators that are idempotent *when re-applied immediately*, which is
a good design choice. But it then **treats the idempotent no-op as an error** by throwing when `ModifiedCount == 0`. So
a correct duplicate becomes a failure (KL-15, §10.4).

**"Twice in a row" is not the same as "replayed later".** `$addToSet` compares whole subdocuments (External: MongoDB
manual, `$addToSet`). The variant subdocument is mapped from `VariantCreatedEvent` and includes `Name`, `Sku`, `Price`,
and `DiscountPrice` (`Apis/Catalog/nShop.Catalog.SyncService.MongoDb/CatalogEvent2DtoProfile.cs:20-22`;
`Apis/Catalog/nShop.Catalog.Client.Abstractions/Dtos/ProductVariantDto.cs:3-13`), which later events mutate in place.
So once a `VariantUpdated` or `VariantPriceChanged` has been applied, a redelivered `VariantCreated` no longer matches
and **appends a second element with the same variant ID** and the creation-time values (§6.3, Inference).

### 2.4 Ordering is per key, and only conditional

- **EventStoreDB stream:** revisions within a stream are contiguous and ordered. External: standard EventStoreDB
  stream semantics.
- **Persistent subscription:** "Ordering is not guaranteed with persistent subscriptions due to the possibility of
  messages being retried". External: EventStoreDB 23.10 docs, *Persistent subscriptions → Considerations*.
- **Kafka:** ordering holds within a partition. The relay sets **key = stream ID** (`ProjectionEventRelayHandler.cs:123`),
  so all events of one aggregate go to the same partition. External: librdkafka's default partitioner
  (`consistent_random`, a CRC32 hash of the key) maps equal keys to the same partition **as long as the partition count
  does not change**; adding partitions remaps keys, and a Java producer (murmur2) would place the same key elsewhere.
  Kafka then preserves the order in which the producer *wrote* those records; it cannot restore an order the relay never
  produced. Nothing is ordered across aggregates, and nothing needs to be.
- **Consumer:** a single consumer loop processes messages strictly in sequence and retries **inline**
  (`KafkaPullServiceWorker.cs:95`, `:120-172`). It does not process a later message until the current one succeeds or
  is dead-lettered. Test-confirmed: `Unresolved_failure_does_not_consume_a_later_message_before_dlq_confirmation`.
  Poll-loop and rebalance mechanics: [Topic 03](./03-kafka-consumers-retry-dlq.md) §2.3 and §2.5.

So per-aggregate ordering holds end to end **unless** one of these happens:

- the relay produces a stream out of append order: explicit `Nack(Retry)`, a server timeout retry, or (Unverified)
  concurrent callbacks within the client buffer. All three are KL-17; [Topic 02](./02-reliable-event-relay.md) §2.6 is
  authoritative;
- the relay **parks** a valid event (after `maxRetryCount` retries, for example during a Kafka outage, KL-39), so it
  never reaches Kafka: a **gap**;
- a message is dead-lettered by the consumer, leaving a **gap** that later events are applied on top of;
- a rebalance lets an evicted member finish writing message *m* after the new owner has already applied *m+1*
  (Inference from Kafka semantics; Topic 03 §2.5). Unguarded writes then land out of order.

### 2.5 The stream revision as a version number

Each projection message carries `x-stream-id` and `x-stream-revision`, which is the event's number within its
aggregate stream (`ProjectionEventRelayHandler.cs:42`, `:117`). The consumer rejects any message whose key does not
equal its stream ID (`KafkaPullServiceWorker.cs:311-342`). Together these give the read side exactly what it needs for
**read-side optimistic concurrency**:

| Incoming revision vs. stored revision | Meaning | Correct action |
| --- | --- | --- |
| incoming == stored + 1 | The next event | Apply it, then store the incoming revision |
| incoming ≤ stored, and the event ID at `stored` matches | A duplicate | No-op (acknowledge) |
| incoming < stored | A stale, old redelivery | No-op (acknowledge) |
| incoming > stored + 1 | A gap: an earlier event is missing | Do not apply. Wait, retry, or alert. |

`nShop.Core/ProjectionRevisionClassifier.cs:34-139` implements exactly this decision table, with the outcomes `Next`,
`Duplicate`, `Stale`, `MissingGap`, `IntegrityViolation`, and `LegacyUnknown`. It has 17 passing test methods (20 cases)
(`Tests/nShop.Catalog.SyncService.Tests/KafkaPullService/ProjectionRevisionClassifierTests.cs`).

**However, production code uses it only to validate root creation** (`MongoDbReadModelSyncEventHandler.cs:127-158`).
The stored `ProjectionRevision` is written once, as 0, and is never advanced (§10.2).

### 2.6 Checkpoints: where progress is remembered

```mermaid
flowchart LR
  subgraph W[Write side]
    CMD[Command handler] -->|append, expected revision| ES[(EventStoreDB stream)]
  end
  ES -->|"$all persistent subscription<br/>group catalog-projection"| RELAY[ProjectionEventRelayHandler]
  RELAY -->|"ProduceAsync, key = stream ID<br/>headers: event id, stream id, revision"| K{{"Kafka catalog-projection"}}
  RELAY -. "C1: Ack, then server checkpoint (periodic)" .-> ES
  K --> W2[KafkaPullServiceWorker<br/>group catalog-api-consumer]
  W2 -. "C2: Commit(offset+1), per message" .-> K
  W2 -->|"MediatR TaskWhenAllPublisher"| H1[CacheSyncNotificationHandler] & H2[ElasticsearchSyncNotificationHandler] & H3[ReadModelSyncNotificationHandler]
  H1 --> R[(Redis)]
  H2 --> E[(Elasticsearch)]
  H3 --> M[("MongoDB<br/>C3 (intended): ProjectionRevision")]
  W2 -->|"after retries or Permanent"| DLQ{{"catalog-projection-dlq"}}
```

| Checkpoint | Owner | Granularity | Durable together with the effect? |
| --- | --- | --- | --- |
| C1: EventStoreDB subscription checkpoint | EventStoreDB server | Periodic | No. The effect is a Kafka record, so duplicates are possible (D1). |
| C2: Kafka committed offset | Kafka group coordinator | Per message, synchronous (`KafkaPullServiceWorker.cs:267-279`) | No. The effects live in 3 other stores (D4). |
| C3: per-document `ProjectionRevision` | The MongoDB document | Per aggregate | **Yes, in principle.** It lives in the same document as the state, so one single-document update could set both atomically. It is not used beyond creation. |

**Staff-level observation:** C3 is the only checkpoint that can be atomic with the effect. That is why read-side
revision guards are the standard way to get "effectively once" over at-least-once transports. This repository built
the C3 field and its classifier, but wired them up only for creation.

### 2.7 Retry, dead-lettering, and head-of-line blocking

Three kinds of failure need three different responses:

| Kind | Example | Right response |
| --- | --- | --- |
| Transient | A network blip or timeout | Retry soon |
| Poison message | Malformed JSON, an unknown type, the KL-11 validation failure | Do not retry. Dead-letter it and alert. |
| Dependency outage | MongoDB is down for 10 minutes | **Pause** consumption (backpressure). Do not dead-letter healthy messages. |

The worker supports three categories (`Permanent`, `Retryable`, `Unclassified`), but its policy only distinguishes
*Permanent* from *everything else*: `shouldRetry = category != Permanent && attempt < maxAttempts`
(`KafkaPullServiceWorker.cs:146`). As a result, a dependency outage that lasts longer than the retry budget
dead-letters perfectly valid messages (§10.6). The poll loop, backoff formula, and DLQ produce/commit ordering are
covered in depth in [Topic 03](./03-kafka-consumers-retry-dlq.md) §2.3–§2.4; this section keeps only what the
projection's correctness depends on.

Inline (blocking) retry preserves order within a partition, but it causes **head-of-line blocking**: every message
behind a slow one has to wait. nShop accepts that trade, choosing order over throughput. It bounds the cost with 3
attempts and exponential backoff from 250 ms up to 5 s (`KafkaPullServiceWorker.cs:281-285`,
`Apis/Catalog/nShop.Catalog.SyncService/appsettings.json`).

### 2.8 Partial failure across several sinks

One Kafka message fans out to three stores, but only **one** offset records progress. Without a distributed
transaction (which nobody should want here), some stores can be updated while others fail. There are two ways to stay
correct:

- Every sink tolerates being re-applied (idempotent and revision-guarded), and the pipeline re-applies to all of them.
- Every sink has its own progress record (a separate consumer group or a per-sink checkpoint), so only the failing
  sinks retry.

nShop uses the first model, but without revision guards. KL-14 (§10.3) is the consequence.

### 2.9 Eventual consistency, staleness, and read-your-writes

A successful `CreateProduct` returns as soon as EventStoreDB accepts the append
(`Apis/Catalog/nShop.Catalog.Api/Handlers/Commands/CreateProductCommandHandler.cs:14-23`). The product becomes visible
to `FindProductById` only after the relay, Kafka, and SyncService have all run. Under Aspire it never becomes visible,
because SyncService is not started at all (KL-18).

Nothing bounds or exposes this staleness. Responses carry no "projected up to revision N" marker, so clients get no
read-your-writes guarantee.

### 2.10 Replay and rebuild

A projection is only as recoverable as its ability to be **rebuilt from the log**. A rebuild needs two things:

1. A way to re-feed history: a new subscription group starting from `Start` (`CATALOG-RELAY-OPERATIONS.md`), or a new
   consumer group within Kafka's retention.
2. Handlers that either tolerate the target's existing state, or an empty target.

In nShop, (1) exists operationally. For (2), replaying onto existing data fails for set-union events (KL-15), and
replaying `ProductUpdatedEvent` always fails (KL-11). Rebuilding today therefore needs an empty target **and** a fix
for KL-11 (Inference from §6.3).

---

## 3. Problems the design is trying to solve

| Problem | Repository mechanism |
| --- | --- |
| The command side must not dual-write to EventStoreDB and Kafka | The relay publishes **from** the event store after the append ([AI: catalog-relay](../ai/services/catalog-relay.md)) |
| Do not lose events while Kafka or a store is down | At-least-once on both hops; commit only after success or a confirmed dead-letter write |
| Keep per-aggregate order | Key = stream ID, a sequential consumer, and blocking retries |
| Isolate poison messages | A failure classifier routes them to a DLQ with a rich envelope (`KafkaPullServiceWorker.cs:200-265`) |
| Make duplicate **creation** safe, including concurrent creation | Insert, then classify duplicate-key errors against `ProjectionRevision`/`LastEventId` |
| Fast reads of several shapes | MongoDB (by ID), Elasticsearch (search), Redis (a cache that is currently never read) |

---

## 4. Repository implementation

| Concern | Component | Source |
| --- | --- | --- |
| Producing projection messages | `ProjectionEventRelayHandler.HandleEventAsync` | `Apis/Catalog/nShop.Catalog.Api/Publishing/ProjectionEventRelayHandler.cs:37-155` |
| Consumer loop, retry, DLQ, commit | `KafkaPullServiceWorker` | `Infrastructure/nShop.Infrastructure.KafkaPullService/KafkaPullServiceWorker.cs:30-342` |
| Failure classification | `CatalogProjectionFailureClassifier.Classify` | `Apis/Catalog/nShop.Catalog.SyncService/CatalogProjectionFailureClassifier.cs:10-22` |
| In-process fan-out | MediatR `TaskWhenAllPublisher` | `Apis/Catalog/nShop.Catalog.SyncService/Program.cs:25-29` |
| MongoDB projector | `MongoDbReadModelSyncEventHandler.HandleAsync` | `Apis/Catalog/nShop.Catalog.SyncService.MongoDb/MongoDbReadModelSyncEventHandler.cs:29-68` |
| Root-creation idempotency | `ValidateCreationMetadata`, `Classify*DuplicateAsync`, `EnforceCreationOutcome` | Same file `:127-292`; `ProjectionRootCreationClassifier.cs` |
| Revision state machine | `ProjectionRevisionClassifier.Classify` | `nShop.Core/ProjectionRevisionClassifier.cs:34-139` |
| Elasticsearch projector | `ElasticsearchSyncNotificationHandler.Handle` | `Apis/Catalog/nShop.Catalog.SyncService/Handlers/ElasticsearchSyncNotificationHandler.cs:24-55` |
| Redis projector | `CacheSyncNotificationHandler.Handle` | `Apis/Catalog/nShop.Catalog.SyncService/Handlers/CacheSyncNotificationHandler.cs:26-55` |
| Read-model shape and revision fields | `ProductDto` (`ProjectionRevision` defaults to −1, meaning legacy) | `Apis/Catalog/nShop.Catalog.Client.Abstractions/Dtos/ProductDto.cs:38-39` |

**Handler execution order in production** is `CacheSyncNotificationHandler`, then `ElasticsearchSyncNotificationHandler`,
then `ReadModelSyncNotificationHandler`. This was runtime-confirmed (S8) using the same MediatR assembly-scan
registration as `Apis/Catalog/nShop.Catalog.SyncService/Program.cs:25-29`. `TaskWhenAllPublisher` calls each handler
in that order and collects the returned tasks before awaiting `Task.WhenAll`; each handler runs synchronously until its
first incomplete `await`, after which the next one starts. So the three store writes are **in flight concurrently**,
and their order matters only for which exception surfaces (§10.5).

---

## 5. Important source references (quick list)

- Ownership, ack, park, and retry in the relay: `ProjectionEventRelayHandler.cs:45-154`.
- Retry decision: `KafkaPullServiceWorker.cs:146`. DLQ then commit: `:174-185`. Commit on success: `:195`.
- Header validation (the key must equal the stream ID): `KafkaPullServiceWorker.cs:311-342`.
- Creation is detected with **`is ProductCreatedEvent`** at `MongoDbReadModelSyncEventHandler.cs:47-52`; the update arm
  at `:59` is unreachable.
- Creation metadata gate: `MongoDbReadModelSyncEventHandler.cs:127-158`. The revision-0 rule is at
  `ProjectionRevisionClassifier.cs:60-65`.
- `ModifiedCount == 0` throws at `MongoDbReadModelSyncEventHandler.cs:346`, `:378`, `:409`, and `:440`.
- Update without a revision guard: `MongoDbReadModelSyncEventHandler.cs:519-541`.
- The inheritance at the heart of KL-11: `Apis/Catalog/nShop.Catalog.Abstractions/DomainEvents/ProductUpdatedEvent.cs`.
- Two places that handle that inheritance correctly: `Apis/Catalog/nShop.Catalog.Abstractions/Aggregates/Product.cs:196-197`
  and `Apis/Catalog/nShop.Catalog.Api/Publishing/IntegrationEventRelayHandler.cs:206-207`.

---

## 6. Step-by-step execution flows

### 6.1 Happy path: `ProductCreatedEvent` (revision 0)

1. `CreateProduct` appends `ProductCreatedEvent` to the new stream `<productId>` with `StreamState.NoStream`, so the
   event's revision is 0.
2. The projection relay classifies the event as Catalog-owned, validates its JSON, and produces it with key
   `<productId>` and the headers `x-event-id`, `x-stream-id=<productId>`, and `x-stream-revision=0`. It acknowledges
   only after Kafka confirms (`ProjectionEventRelayHandler.cs:110-137`).
3. The worker consumes the message, validates the headers, resolves the type (`LoadEventType` →
   `nShop.Catalog.Abstractions`), deserializes it, and publishes an `EventNotification`
   (`KafkaPullServiceWorker.cs:287-309`).
4. Three handlers start concurrently:
   - **Redis:** `SetAsync(CatalogApi:<ProductDto FullName>:<id>, ProductDto JSON)`, with no TTL
     (`CacheSyncNotificationHandler.cs:26-31`).
   - **Elasticsearch:** `IndexAsync`, which sends `PUT /productindexdocument/_doc/<id>`
     (`ElasticsearchSyncNotificationHandler.cs:24-31`).
   - **MongoDB:** `CreateProductAsync` validates the metadata (stream ID == product ID, revision 0, created-event
     kind), then calls `InsertOne` with `ProjectionRevision=0` and `LastEventId=<event id>`
     (`MongoDbReadModelSyncEventHandler.cs:488-517`).
5. When all three succeed, the worker commits `offset+1` (`KafkaPullServiceWorker.cs:195`).

**Duplicate creation** (via any of D1–D5): `InsertOne` throws a duplicate-key error. The handler first checks that the
conflict is on `_id` (`TryIdentifyRootDuplicate`) and loads the existing document. `ProjectionRootCreationClassifier`
then returns `Duplicate` when the stored revision is 0 and the event ID matches, which counts as a no-op success.

Test-asserted (Docker, not run) by integration tests that were **not executed in this session**:
`Tests/nShop.Catalog.MongoDb.IntegrationTests/MongoDbRootCreationTests.cs:79` and `:154`
(`Concurrent_same_root_creation_converges`).

### 6.2 Defect trace: `ProductUpdatedEvent` (KL-11), runtime-confirmed in-process

```mermaid
sequenceDiagram
  participant API as UpdateProductCommandHandler
  participant ES as EventStoreDB
  participant RL as ProjectionEventRelayHandler
  participant K as Kafka catalog-projection
  participant W as KafkaPullServiceWorker
  participant C as Cache handler
  participant X as Elasticsearch handler
  participant M as Mongo handler
  participant D as catalog-projection-dlq
  API->>ES: append ProductUpdatedEvent (revision n ≥ 1)
  ES->>RL: deliver event
  RL->>K: key=id, x-stream-revision=n
  RL->>ES: Ack
  K->>W: consume (offset o)
  W->>C: Handle (concurrently)
  W->>X: Handle (concurrently)
  W->>M: Handle (concurrently)
  C-->>W: SetAsync(full DTO from update) OK
  X-->>W: IndexAsync PUT _doc/id OK
  M->>M: "is ProductCreatedEvent" → true (subclass)
  M->>M: ValidateCreationMetadata: revision n ≠ 0
  M-->>W: InvalidDataException
  W->>W: classify → Permanent (no retry)
  W->>D: envelope (attempts=1)
  W->>K: Commit(o+1)
```

| Step | Evidence | Status |
| --- | --- | --- |
| 1. `ProductUpdatedEvent : ProductCreatedEvent`, and it adds no members | `Apis/Catalog/nShop.Catalog.Abstractions/DomainEvents/ProductUpdatedEvent.cs` | Observed |
| 2. Every update event has revision ≥ 1. Streams are created only by `AddAsync(NoStream)`, so revision 0 is always the created event. | `EventStoreDBRepository.cs:72-88`; `UpdateProductCommandHandler.cs:28` → `UpdateAsync` | Observed |
| 3. The relay forwards the event unchanged, with its true revision | `ProjectionEventRelayHandler.cs:42`, `:110-125` | Observed |
| 4. The consumer resolves and deserializes the **runtime type** `ProductUpdatedEvent` | `KafkaPullServiceWorker.cs:287-309` | Observed; Runtime-confirmed S2a |
| 5. `HandleAsync` tests `is ProductCreatedEvent` before its switch, and the test is true | `MongoDbReadModelSyncEventHandler.cs:47-52` | Observed; Runtime-confirmed S1 |
| 6. `ValidateCreationMetadata` gets `IntegrityViolation` from the classifier ("Initial root creation requires revision 0.") and throws `InvalidDataException` | `:127-158`; `ProjectionRevisionClassifier.cs:60-65` | Runtime-confirmed S1 (exact message) |
| 7. No MongoDB write happens. The `ProductUpdatedEvent` arm at `:59` is unreachable. | `:59` | Runtime-confirmed S1, S2a (0 update and 0 insert calls) |
| 8. The `catch (Exception)` in `CreateProductAsync` logs and **rethrows**, so the exception type is preserved | `:513-516` | Observed; Runtime-confirmed S1 |
| 9. `InvalidDataException` is classified `Permanent`, goes to the DLQ on attempt 1, and the source offset is committed | `CatalogProjectionFailureClassifier.cs:18`; `KafkaPullServiceWorker.cs:146`, `:174-185` | Runtime-confirmed S2a (`attempts=1`, `category=Permanent`, offset 8 committed for offset 7) |
| 10. Redis and Elasticsearch have **already applied** the update | `TaskWhenAllPublisher` | Runtime-confirmed S2a (Redis) and S2b (Elasticsearch `PUT _doc`) |
| 11. No other path updates the MongoDB product fields, and no other projector exists | grep of `Apis/Catalog` | Observed |
| 12. No test runs any non-creation event through the MongoDB handler | The test files never mention `ProductUpdatedEvent` | Observed |

**Conclusion:** KL-11 is **runtime-confirmed in-process**. After a product is created, its MongoDB document never
reflects `UpdateProduct`: name, slug, description, category, tags, images, groups, and `UpdatedAt` all stay as they
were. Elasticsearch and Redis do get the update.

The one part not exercised is a real MongoDB server, which this path never reaches. A real EventStoreDB → Kafka run was
not performed, because Docker was unavailable.

**Why the same inheritance does not break the other components:**

- The aggregate's `Project` switch and the integration relay mapping both list `ProductUpdatedEvent` **before**
  `ProductCreatedEvent`. See `Product.cs:196-197` (with a comment explaining why) and `IntegrationEventRelayHandler.cs:206-207`.
- Elasticsearch and Redis also test the created type first. But their create and update branches do equivalent work,
  so the misrouting has no visible effect there. Elasticsearch ends up calling the index API instead of the intended
  `_update` API (Runtime-confirmed S2b, KL-12).

The bug only bites where the two branches differ in meaning, which is MongoDB.

### 6.3 Duplicate delivery: the idempotency matrix

This matrix shows what happens when the **same** event is applied a second time, **immediately after the first
application** (no later event of the same aggregate has been applied in between). That is the pattern for D2, D4, and
D5. D1 (and a rebuild onto existing data) replays a **window**, so later events may already be in the read model; see
the replay-window caveat below the table.

| Event | MongoDB | Elasticsearch | Redis | Net effect of the duplicate |
| --- | --- | --- | --- | --- |
| ProductCreated / CategoryCreated | Duplicate key, classified `Duplicate`, so OK | Indexed again (same document) | Set again | Converges. Test-asserted (Docker, not run). |
| ProductUpdated | **Always fails** (KL-11), whether or not it is a duplicate | Indexed again | Set again | MongoDB stays stale regardless |
| CategoryUpdated / Published / Unpublished, ProductPublished / Unpublished | `$set`; `ModifiedCount` 0 is **not checked**, so OK | Ignored | Ignored for category events; `RemoveAsync` for product events | Converges |
| VariantCreated, VariationDimensionAdded | `$addToSet` is a no-op, `ModifiedCount` is 0, so it throws **`SyncHandlerException`**, classified Unclassified: 3 attempts, then DLQ | Ignored | `RemoveAsync` | The data is correct, but there is a **spurious DLQ record**, about 0.75 s of backoff, and 3× the work (Runtime-confirmed S3, S6) |
| VariantUpdated, VariantPriceChanged | Positional `$set` is a no-op, `ModifiedCount` is 0, so it throws, then DLQ | Ignored | `RemoveAsync` | Same as the row above. A **legitimate** command that sets an unchanged value also takes this path (Inference: the aggregate does not reject same-value updates, `Product.cs:152-190`). |

`ModifiedCount == 0` for an `$addToSet` of an identical subdocument, or for a `$set` to the current value, is MongoDB
server semantics (External). The harness simulates it with an acknowledged result of `matched=1`, `modified=0`.

**Practical consequence (Inference, built from confirmed parts):** every Catalog API restart makes the projection relay
re-produce the events written since its last EventStoreDB checkpoint (D1). SyncService then dead-letters every
`VariantCreated`, `VariationDimensionAdded`, `VariantUpdated`, or `VariantPriceChanged` in that window whose effect is
unchanged in the read model.

**Replay-window caveat: a duplicate variant element (Inference; not reproduced; not yet a registered KL).** Suppose a D1
window contains `VariantCreated(v, price 10)` followed by `VariantPriceChanged(v, 12)`, and both were already applied.
On redelivery:

1. `$addToSet` compares the stored element `{…, Price: 12}` with the incoming `{…, Price: 10}`. They differ, so
   MongoDB **appends a second element with the same variant ID** (`ModifiedCount = 1`, so no exception)
   (`MongoDbReadModelSyncEventHandler.cs:399-411`; External: `$addToSet` whole-document equality).
2. `VariantPriceChanged` matches with `ElemMatch` on the variant ID and updates the **first** matching element through
   the positional `$` (`:364-378`). That element already has price 12, so `ModifiedCount = 0`, `SyncHandlerException`,
   3 attempts, DLQ.
3. Final state: `Variants` holds two elements for `v`, one with the stale price 10. Nothing later removes it.

So KL-15's "the data is correct, only the DLQ record is spurious" holds only for an immediate duplicate. A replay
window can **corrupt** the variant list. A revision guard (§10.2) prevents both outcomes; checking `ModifiedCount`
alone cannot.

### 6.4 Retry and dead-letter state machine (per message)

```mermaid
stateDiagram-v2
  [*] --> Attempt
  Attempt --> Commit: all handlers OK
  Attempt --> Classify: any handler throws (exception of the first faulted handler in registration order)
  Classify --> DLQ: Permanent
  Classify --> Backoff: Retryable or Unclassified, attempt < max
  Classify --> DLQ: Retryable or Unclassified, attempt == max
  Backoff --> Attempt: delay = min(initial·2^(n-1), max)
  DLQ --> Commit: DLQ delivery confirmed
  DLQ --> Reconnect: DLQ produce failed (offset not committed)
  Commit --> [*]: commit succeeded
  Commit --> Reconnect: commit throws (offset not committed)
  Reconnect --> [*]: close consumer, wait 1 s, rejoin, message redelivered
```

Sources: `KafkaPullServiceWorker.cs:110-198`, `:200-265`, and `:267-279` (commit), with the reconnect loop at `:41-78`.
Test-confirmed:
`Retry_exhaustion_publishes_preserving_dlq_envelope_before_commit`,
`Dlq_failure_leaves_source_offset_uncommitted_and_reconnects`, and
`Commit_failure_stops_the_consumer_without_processing_another_message`. [Topic 03](./03-kafka-consumers-retry-dlq.md)
§2.3 is authoritative for the loop itself.

### 6.5 Reordering through relay retry (KL-17), not runtime-confirmed

This diagram shows only the first of KL-17's three mechanisms (explicit `Nack(Retry)`); the server-timeout retry and
the possible callback concurrency are analyzed in [Topic 02](./02-reliable-event-relay.md) §2.6–§2.7. What matters
here is the **projection-side consequence**.

```mermaid
sequenceDiagram
  participant ES as EventStoreDB (group catalog-projection)
  participant RL as Projection relay
  participant K as Kafka partition p
  ES->>RL: event r (VariantCreated)
  RL-xK: ProduceAsync fails (transient)
  RL->>ES: Nack(Retry)
  ES->>RL: event r+1 (VariantPriceChanged)
  RL->>K: produce r+1  ✔
  ES->>RL: event r (retry)
  RL->>K: produce r    ✔  (now after r+1)
```

- **The vendor documents that this can happen:** "Ordering is not guaranteed with persistent subscriptions due to the
  possibility of messages being retried" (External).
- **Consequence in this repository, if it happens (Inference):** SyncService applies `VariantPriceChanged` first. The
  variant does not exist yet, so `MatchedCount == 0` throws `SyncHandlerException`, and the message goes to the DLQ after
  3 attempts. `VariantCreated` then applies. The read model is left with the **old price** permanently.
- **Not verified:**
  - whether the EventStoreDB .NET client invokes the handler sequentially, that is, whether `r+1` can be delivered while
    `r` waits to be retried, given a buffer size of 10;
  - how long the server waits before retrying.

  Settling either question needs a real EventStoreDB run (an open question).

---

## 7. Design patterns and principles

| Pattern | Where | Notes |
| --- | --- | --- |
| **Materialized View / CQRS read model** | The MongoDB, Elasticsearch, and Redis projections | Three views of one history, each shaped for its queries |
| **Event relay** (log-tailing publisher; the event store acts as an outbox) | `Publishing/*` | Avoids dual writes. See [Topic 02](./02-reliable-event-relay.md). |
| **Idempotent Receiver** (EIP) | Root creation only | Implemented by insert plus identity classification, not by a processed-message table |
| **Dead Letter Channel** (EIP) | `catalog-projection-dlq` | The envelope (`KafkaPullServiceWorker.cs:384-401`) keeps the source topic, partition, offset, key, value (as the consumed UTF-8 string), headers (base64), consumer group, attempt count, category, exception type and message, failure time, and the parsed event ID, stream ID, and revision. The DLQ record's own key is the source key. |
| **In-process publish–subscribe** | A MediatR notification with 3 handlers | Fan-out with a shared fate (one offset) |
| **Strategy via delegates** | The `ClassifyException`, `LoadEventType`, and `IsSupportedEventType` options | Keeps `KafkaPullServiceWorker` generic and testable |
| **Ports and adapters** | `IReadModelSyncFactory`, `IReadModelSyncEventHandler`, `IReadModelSyncDataReader<T>` | MongoDB is one adapter, selected by `SyncHandlerType` |
| **Seams for testing** | Consumer and producer factory delegates in the worker's constructor | They enable the 22 broker-free worker tests and this topic's harness |
| **Type-test dispatch** (`is` / pattern `switch`) | All handlers | **Fragile when events inherit from each other.** The result depends on check order, and the compiler cannot warn about subsumption inside `if` chains (KL-11). |

**A principle in tension: the Liskov Substitution Principle applied to messages.** Making `ProductUpdatedEvent` a
subtype of `ProductCreatedEvent` asserts that an update *is a* creation. Every consumer that asks "is this a creation?"
then gets the wrong answer.

Events are facts. Share payload through **composition** (a common DTO property) or a common **abstract** base. Never
derive one fact from another.

---

## 8. Architectural decisions and trade-offs

| Decision | Rationale (documented, or *inferred*) | Trade-off |
| --- | --- | --- |
| A two-stage pipeline: EventStoreDB → Kafka → SyncService | *Decouples the projection workers from EventStoreDB. Kafka adds retention, consumer groups, and fan-out to future consumers.* | Two at-least-once hops, two checkpoints, and a reordering risk at the relay (KL-17). The vendor recommends catch-up subscriptions when ordering is required (External). |
| The projection topic carries **raw domain events**, not integration events | The relay says the value "retains identical domain event JSON format" (`ProjectionEventRelayHandler.cs:110-111`) | Read models depend on internal event schemas. That is acceptable inside a single bounded context. |
| Key = stream ID | Per-aggregate ordering in Kafka | A hot aggregate becomes a hot partition (Inference) |
| One sequential consumer that commits per message | Simplicity, strict order, precise progress | Throughput is bounded by the slowest of the 3 stores plus a synchronous commit, per message, with no batching (Inference; nothing has been measured) |
| One message → three stores, one offset, run concurrently | Lower latency than running them in sequence; one place to configure | A shared fate: partial writes (KL-14), masked failures (KL-32), and one slow store slows all three |
| Bounded retry then DLQ for every non-permanent failure | Keeps the partition moving, so a poison message never blocks forever | Dependency outages turn into read-model data loss unless the DLQ is replayed (KL-33), and there is no replay tool |
| Revision metadata carried end to end, but guards **only on creation** | *A staged rollout. The commits go "propagate projection event metadata" → "propagate metadata to MongoDB projections" → "enforce revision-aware projection root creation" (`git log`).* | Updates are not protected yet. Stored revisions stay at 0, so turning on strict `Next` checks later needs a backfill or rebuild. |
| Insert-then-classify for roots, rather than upsert | An upsert would silently overwrite; classification detects integrity violations and legacy documents | More code, plus a read after each conflict, in exchange for a much stronger integrity signal |

---

## 9. What the implementation does well

1. **It commits after the effect and writes the DLQ before committing.** Acknowledgements are ordered correctly on
   both hops: a message leaves the partition only once its effect, or its dead-letter record, is durable.
   Test-confirmed by:
   - `Successful_dispatch_commits_the_next_offset_after_all_handlers_complete`
   - `Dlq_failure_leaves_source_offset_uncommitted_and_reconnects`
   - `Dlq_success_followed_by_commit_failure_is_not_reported_as_success`
2. **It preserves order under retry.** Retries happen inline, and a commit failure stops the consumer instead of letting
   it move on (`Commit_failure_stops_the_consumer_without_processing_another_message`). Many hand-written consumers get
   this wrong by committing asynchronously, or by processing the next message while still retrying.
3. **It checks metadata integrity.** Every message must have a valid event ID, a stream ID equal to its Kafka key, and a
   parseable revision (`KafkaPullServiceWorker.cs:311-342`). That is what makes per-aggregate reasoning possible
   further downstream.
4. **Root creation is rigorously idempotent.** It distinguishes duplicate, stale, legacy, and integrity-violation
   outcomes. It identifies *which* unique index conflicted, and it converges under concurrent creation (Docker test
   `Concurrent_same_root_creation_converges`). This is the right shape for the rest of the projector.
5. **The revision classifier is pure and exhaustively tested.** It covers overflow, legacy sentinels, and gaps across
   17 tests, all passing. The hard thinking is done and reusable.
6. **The DLQ envelope is operations-grade.** It holds enough to replay or debug without the source topic: the original
   value string and base64 headers, the partition and offset, and the stream ID and revision. (It does not carry the
   exception stack trace or which of the three sinks failed; see KL-32.)
7. **It uses write operators that are idempotent on immediate re-application.** There is no `$inc` and no
   unconditional array push. The `ModifiedCount` check (KL-15) and the replay-window `$addToSet` caveat (§6.3) are what
   spoil this.
8. **It is testable.** The consumer and producer factories, plus the classifier delegates, made a broker-free harness
   possible in this session without touching production code.
9. **Its documentation is honest.** `CATALOG-RELAY-OPERATIONS.md` states the at-least-once limits, the partial-write
   risk, and the rebalance caveat explicitly.

---

## 10. What could be improved

Each item below covers the current behavior, the evidence, the impact, when the problem occurs, possible improvements
with their trade-offs, and how confident the finding is.

### 10.1 KL-11: product updates never reach MongoDB (confirmed defect, high)

- **Current behavior:** see §6.2.
- **Impact:** `FindProductById` keeps returning the name, description, and other fields from creation time, forever.
  Elasticsearch search results and Redis disagree with MongoDB, and every update produces a DLQ record.
- **When it occurs:** on every `UpdateProduct` call. No special timing is needed.
- **Improvement options:**
  - (a) Check the derived type first, or dispatch on the exact type (`switch (@event.GetType())`, or a
    `Dictionary<Type, Func<...>>`). This is cheap and local.
  - (b) Remove the inheritance by making `ProductUpdatedEvent` derive from `ProductEvent` and duplicating or composing
    its fields. Persisted JSON is unaffected because the JSON property names do not change. However, **any
    `is ProductCreatedEvent` check elsewhere would change behavior**, so audit them all first (KL-05, KL-06).
  - (c) Add a projection test for every event type (§14, Exercise 2).
- **Recovery after a fix:** the existing DLQ records can be replayed only once the fix is deployed. Alternatively,
  rebuild the `ProductDto` collection from `Start` (§2.10).
- **Confidence:** high. Runtime-confirmed in-process (S1, S2a, S7, S8). A real MongoDB is never reached on this path.

### 10.2 KL-13: no revision guard after creation (confirmed design gap; the risk depends on reordering)

- **Current behavior:** MongoDB updates filter only by `Id`, and `ProjectionRevision` stays at 0. Elasticsearch and
  Redis writes are unconditional (`MongoDbReadModelSyncEventHandler.cs:106-122`, `:452-486`, `:519-541`).
- **Impact today:** with immediate duplicates, the absolute `$set` operations still converge (§6.3). Harm therefore
  requires **reordering** (KL-17, or a rebalance overlap, §2.4), a **gap** (a parked or dead-lettered event), a
  manual out-of-order DLQ replay, or a **replay window** that re-applies `$addToSet` after later mutations (§6.3). In
  those cases, stale data can silently overwrite newer data or duplicate array elements.
- **Improvement:** apply the classifier to every event.
  - In MongoDB, make the update filter `{_id, ProjectionRevision: incoming-1}` and add
    `$set ProjectionRevision: incoming, LastEventId: id` to the update.
  - When `MatchedCount == 0`, load the document and classify it: a Duplicate or Stale event is acknowledged; a
    MissingGap is retried or alerted.

  This stores state and checkpoint atomically in one document (C3, §2.6).
- **Trade-offs:**
  - Strict `Next` checks turn every gap into a blocked aggregate. That is the correct behavior, but it needs alerting
    and an operator path.
  - Existing documents at revision 0, or legacy −1, need a backfill or rebuild first.
  - Category events need the same treatment.
- **Confidence:** high that the gap exists (Observed). Medium on its production impact, which depends on how often
  reordering and gaps occur.

### 10.3 KL-14: partial application across stores (confirmed)

- **Current behavior:** when one store fails, the others stay updated. A retry re-applies all three, and a dead-lettered
  message leaves them **permanently** divergent. Runtime-confirmed S2a: Redis held the new name while MongoDB failed.
- **Improvement options:**
  - **Per-sink consumer groups:** three workers or groups, each with its own offset and its own DLQ. A failure in one
    sink then never affects the others.
  - Or keep one group but give each sink its own revision checkpoint (C3 per store), so re-application is a no-op.
- **Trade-offs:** three groups mean three times the consumption and independent lag, so the stores also become only
  eventually consistent *with each other*. In return, each sink becomes independently replayable, which is a big
  operational win.
- **Confidence:** high.

### 10.4 KL-15: idempotent no-ops treated as failures (code path confirmed; the MongoDB semantics are External)

- **Current behavior:** `ModifiedCount == 0` throws `SyncHandlerException`, which is classified Unclassified: 3
  attempts, then the DLQ (Runtime-confirmed S3, S6).
- **Impact:** spurious DLQ traffic after every relay restart (D1), latency spikes from backoff, and legitimate
  same-value updates sent to the DLQ. Real data damage happens if someone "fixes" these DLQ records by replaying them
  out of order, and in the replay-window case of §6.3, where a redelivered `VariantCreated` appends a stale duplicate
  variant before the following update is dead-lettered (Inference).
- **Improvement:** check `MatchedCount` (does the parent document exist?) separately from `ModifiedCount` (did anything
  change?), and treat `Matched == 1 && Modified == 0` as success. That removes the spurious DLQ records but **not** the
  duplicate-variant case; for that, filter `$addToSet` on "no element with this variant ID" (or use the revision guard
  from §10.2, which classifies duplicates explicitly).
- **Confidence:** high for the code path. The MongoDB behavior is External.

### 10.5 KL-32 (new): failure classification depends on handler order

- **Current behavior:** `TaskWhenAllPublisher` returns `Task.WhenAll(tasks)` over the handler tasks in registration
  order (MediatR source, External). When several tasks fault, the `WhenAll` task's `AggregateException` lists their
  exceptions **in task-array order**, not in the order they happened, and `await` rethrows only the first inner
  exception. (Microsoft's docs promise only that the exceptions are aggregated; the array order is .NET runtime
  implementation behavior, confirmed here by S7.) The production order is Cache → Elasticsearch → MongoDB (S8), so a
  transient Redis or Elasticsearch error masks a Permanent MongoDB error, and the message is retried 3 times.
  - Runtime-confirmed S7: with the transient handler first, the result was `Unclassified` with 3 attempts; with it last,
    `Permanent` with 1 attempt.
  - The classifier's `AggregateException` branch (`CatalogProjectionFailureClassifier.cs:12-14`) is never reached
    through `await`.
- **Impact:** low today: extra retries and a misleading DLQ category. It matters more if categories ever drive alerting.
- **Improvement:** read the `.Exception` (an `AggregateException`) of the `Task.WhenAll` task and classify by the
  **most severe** inner exception. Alternatively, classify per sink, which falls out naturally from §10.3.
- **Confidence:** high.

### 10.6 KL-33 (new): dependency outages are dead-lettered like poison messages

- **Current behavior:** `Retryable` and `Unclassified` share the same bounded budget (`KafkaPullServiceWorker.cs:146`).
  The budget is roughly 3 attempts, each with its own driver timeout, plus 250 ms + 500 ms of backoff. If MongoDB,
  Elasticsearch, or Redis stays unavailable longer than that, every message consumed during the outage goes to the DLQ
  and its offset is committed.
- **Impact:** read-model gaps for every affected aggregate. Combined with §10.7, later events for those aggregates
  either silently do nothing or are dead-lettered too, a cascade. The repository has no DLQ consumer and no replay tool.
- **Improvement:**
  - For `Retryable` failures, retry without a bound (or with a much larger one) while pausing the partition
    (`consumer.Pause`) or holding the message (backpressure), with health signals and alerts.
  - Reserve the DLQ for `Permanent` failures, and for `Unclassified` failures once their budget is spent.
  - Add a DLQ replay tool that re-publishes envelopes **in source-offset order per key**.
- **Trade-off:** a blocked consumer builds up lag that has to be monitored. That is still better than silent divergence.
- **Confidence:** high for the code (Observed). The outage scenario is an Inference.

### 10.7 KL-36 (new): inconsistent behavior when the root document is missing

- **Current behavior:** `$set`-style handlers (publish, unpublish, category updates) **silently do nothing** when no
  document matches. (`UpdateProductAsync` is written the same way, but it is unreachable because of KL-11.) `$addToSet`
  and positional handlers **throw**, and the message is dead-lettered (Runtime-confirmed S4).
- **Impact:** after a creation is dead-lettered (KL-33), some later events vanish silently while others produce DLQ
  noise. Neither outcome shows up as "aggregate X is missing from the read model".
- **Improvement:** with revision guards in place, a missing root becomes a `MissingGap` classification handled by one
  consistent policy.
- **Confidence:** high.

### 10.8 KL-34 (new): the Redis write-through stores a lossy DTO (latent)

- **Current behavior:** on create and update, Redis stores a `ProductDto` mapped from the event alone. That DTO has
  `State=Draft`, no variants, and `ProjectionRevision=-1` (Runtime-confirmed S2a). Other product events delete the key.
- **Impact:** none today, because nothing reads Redis (Observed; KL-18). If a reader is ever added, a cached product
  would show the wrong publication state, and no variants, after any update.
- **Improvement options:**
  - Switch to invalidate-only (delete the key on every event) and let readers fill the cache from MongoDB (cache-aside).
  - Or write the **projected MongoDB document** to Redis after the MongoDB write succeeds, using a revision
    compare-and-set.
- **Confidence:** high for the behavior. The impact is latent.

### 10.9 KL-35 (new): a test that passes for the wrong reason

- `Mongo_failure_propagates_from_the_read_model_handler` uses the stream ID `"test-key"`, which is not a GUID. The
  handler therefore throws `InvalidDataException` during metadata validation, **before** it ever reaches the failing
  MongoDB proxy (Runtime-confirmed S5). With `maxAttempts = 1`, the test never asserts the category.
- **Lesson:** assert the *reason* for a failure (its exception type or DLQ category), not just that something reached
  the DLQ. For contrast, a valid creation that does reach the proxy produces a `MongoException`, classified
  `Unclassified` (S5b).

### 10.10 KL-17: reordering at the relay (a risk, not confirmed in this repository)

See §6.5. The vendor documents that it can happen; its practical probability and the client's sequential behavior are
unverified. With revision guards (§10.2) and a policy of retrying on `MissingGap`, this risk becomes recoverable instead
of silent.

---

## 11. Failure scenarios and edge cases

| # | Scenario | What happens | Status |
| --- | --- | --- | --- |
| F1 | A product update (normal operation) | MongoDB is not updated and a DLQ record is written; Elasticsearch and Redis are updated | Runtime-confirmed (KL-11) |
| F2 | The Catalog API restarts | Events since the last EventStoreDB checkpoint are re-produced; SyncService dead-letters variant events whose effect is unchanged, and a re-applied `VariantCreated` that was later updated appends a stale duplicate variant (§6.3) | Inference from Observed + External + S6 |
| F3 | SyncService crashes after the Redis and Elasticsearch writes but before the MongoDB write | Nothing was committed, so the whole message is redelivered and re-applied | Observed (`:195`) + Test-confirmed reconnect behavior |
| F4 | MongoDB is down for longer than the retry budget | Every message consumed during the outage is dead-lettered, leaving gaps and a cascade (KL-33, KL-36) | Inference from Observed code |
| F5 | Kafka is unavailable for the DLQ write | The source offset is not committed; the consumer reconnects and the message is redelivered | Test-confirmed (`Dlq_failure_leaves_source_offset_uncommitted_and_reconnects`) |
| F6 | Poison JSON or an unknown type | Classified Permanent and sent to the DLQ on attempt 1 | Test-confirmed (`Unsupported_type_or_malformed_payload_goes_directly_to_dlq`) |
| F7 | The message key ≠ stream ID, or the revision header is missing | Classified Permanent and sent to the DLQ | Test-confirmed (`Malformed_projection_metadata_goes_directly_to_dlq`) |
| F8 | A legacy MongoDB document (revision −1) when a create is redelivered | `LegacyUnknown` throws a Retryable exception; after 3 attempts the message goes to the DLQ. The outcome is deterministic, yet it is retried anyway. | Observed (`EnforceCreationOutcome` and the classifier) + Test-asserted (Docker, not run) |
| F9 | A relay `Nack(Retry)` while later events of the same stream keep flowing | Possible reordering in Kafka (§6.5) | External + Inference; unverified in this repository |
| F10 | Two Catalog API instances | With `maxSubscriberCount: 1`, the second subscriber cannot join the group | Inference; the server behavior is Unverified |
| F11 | Long processing or retries vs. Kafka's `max.poll.interval.ms` (default 300 s) | The member is evicted; another member reprocesses from the last commit while the first may still be writing, so two writers can apply adjacent events out of order (§2.4) | Inference from Kafka semantics (External); mechanics in [Topic 03](./03-kafka-consumers-retry-dlq.md) §2.5 |
| F12 | A client reads right after `CreateProduct` | `NotFound` until the projection completes, or forever under Aspire (KL-18) | Observed |
| F13 | A legitimate update that changes nothing (for example, the same price) | Treated like a duplicate and sent to the DLQ (KL-15) | Inference built on Runtime-confirmed S3 |
| F14 | The relay parks a valid event (Kafka down for about 5 minutes, KL-39) | The event never reaches Kafka; later events of that aggregate are applied on top of the gap with no detection | Inference from Observed config + External semantics; see [Topic 02](./02-reliable-event-relay.md) §2.7 |

---

## 12. Alternative designs

| Alternative | How it works | Benefits | Costs | Prefer it when |
| --- | --- | --- | --- | --- |
| A. **Revision-guarded writes in every store** | MongoDB: a conditional filter on `ProjectionRevision`. Elasticsearch: index with `version=<revision>&version_type=external`, which rejects stale writes with a 409 (External: Elasticsearch optimistic concurrency). Redis: a Lua compare-and-set against a stored revision, or invalidate-only. | Effectively-once per store; tolerates both duplicates *and* reordering; uses metadata that already exists | A gap-handling policy, a backfill of existing documents, and more code per handler | The default choice for this repository, since the building blocks exist |
| B. **Per-sink consumer groups** | One worker or group per store (MongoDB, Elasticsearch, Redis) | Isolated failures, DLQs, and replay; removes KL-14 and KL-32 | 3× consumption; the stores become only eventually consistent with each other | The stores differ in reliability and latency, which is true here |
| C. **A catch-up subscription per projection, with its checkpoint stored in the read model** | Each projector reads EventStoreDB `$all` directly and writes `{state, checkpoint}` in one MongoDB transaction | An exactly-once *effect* **for that one store** (the checkpoint commits atomically with the state); guaranteed ordering (the vendor recommends catch-up for ordering); no Kafka hop | Couples projectors to EventStoreDB; no fan-out to non-Catalog consumers; cross-store atomicity is still impossible | There is one primary read model, and ordering matters more than decoupling |
| D. **An inbox, or processed-events table** | Record `(consumer, eventId)` and skip IDs already seen | Generic deduplication that does not depend on the operation type | An extra write per event; does not solve reordering; needs a retention policy | The side effects are not idempotent (emails, payments) |
| E. **Pause on a dependency outage** | `Retryable` pauses the partition and retries indefinitely; the DLQ is reserved for poison messages | No data loss during outages | Lag grows; alerting is required | Always worth having alongside A or B |
| F. **Blue/green rebuild** | Build `ProductDto_v2` from `Start` in a new group, then switch readers over | Safe schema evolution; recovery from KL-11-style bugs | Double storage during the rebuild; readers need a level of indirection | After any fix to projection logic |
| G. **Exact-type dispatch** | `switch (evt.GetType())`, or a handler registry keyed by `Type` | Removes the subtype hazard (KL-11) | Every concrete type must be registered explicitly | Always, whenever events form a class hierarchy |

---

## 13. Real-world engineering lessons

1. **At-least-once delivery is a contract that every consumer must honor.** The transport can only promise not to lose
   messages; correctness lives in `apply`.
2. **An idempotent no-op is a success.** Do not use `ModifiedCount`, rows-affected counts, or `IsChanged` as failure
   signals for idempotent operations. Keep "target missing" separate from "nothing changed".
3. **Put the checkpoint next to the state.** The only checkpoint that can be atomic with an effect is one stored in the
   same record. That is why per-document revisions beat consumer offsets for correctness.
4. **Sharing an offset means sharing a fate.** One acknowledgement for N side effects guarantees windows of partial
   failure. Choose deliberately between idempotent re-application and per-sink progress.
5. **Poison messages and outages are different problems.** Dead-letter poison messages; apply backpressure during
   outages. A DLQ without a replay tool is a data-loss sink with good logging.
6. **Events are facts, so do not derive one fact from another.** Type-test dispatch combined with inheritance produces
   silent, order-dependent bugs. This codebase got the ordering right in 2 of 5 places.
7. **Finish staged migrations, or make the unfinished state obvious.** The revision work stopped at creation, so the
   repository *looks* revision-aware without being so. That is more dangerous than an obvious gap.
8. **Test the reason, not just the outcome.** KL-35 shows how a test can stay green while no longer exercising what its
   name promises.
9. **Verify subtle defects with the cheapest faithful harness.** Faking only at the network boundaries (S1–S8) produced
   strong evidence in minutes, with no Docker.

The questions a Staff engineer would ask in review:

- What is the projection's correctness invariant?
- Which component stores the evidence for it?
- What happens to that invariant on redelivery, reordering, a gap, or a partial failure?
- How would we detect a violation, and how would we repair it?

---

## 14. Practical exercises

| # | Exercise | Hints and locations | Expected outcome |
| --- | --- | --- | --- |
| 1 | Run the verification harness and explain each scenario's output in your own words | `docs/knowledge-base/tools/verification/topic-01-projection/`: run `dotnet restore --configfile nuget.config; dotnet run --no-restore` | You can map S1–S8 to §6 and §10 without rereading them |
| 2 | On a scratch branch, write a failing test that runs `ProductUpdatedEvent` through `MongoDbReadModelSyncEventHandler`. No Docker is needed: reuse `MongoClientProxy`, but **record** calls instead of throwing. | `Tests/nShop.Catalog.SyncService.Tests/KafkaPullService/KafkaPullServiceWorkerTests.cs:970-1010` | The test fails with `InvalidDataException`; after the fix, it observes one `UpdateOneAsync` call |
| 3 | Design a revision-guarded `UpdateProductAsync`: the filter, the update, and the handling of `MatchedCount == 0` using `ProjectionRevisionClassifier` | `MongoDbReadModelSyncEventHandler.cs:519-541`; `ProjectionRevisionClassifier.cs` | A design that classifies Next, Duplicate, Stale, and MissingGap, plus a backfill plan for revision-0 documents |
| 4 | Fill in the idempotency matrix (§6.3) for the **reordered** case, where event r+1 arrives before r | §2.4, §6.5 | You can say which events converge, which are lost, and which are dead-lettered |
| 5 | Propose Elasticsearch external versioning. Which header supplies the version, and what happens on a 409? | `ElasticsearchSyncNotificationHandler.cs:24-55`; `x-stream-revision` | The handler treats a 409 as a duplicate or stale event to acknowledge, not as an error |
| 6 | Design a DLQ replay tool: its input, ordering, safety checks, and the cases where replay is unsafe | `KafkaPullServiceWorker.cs:200-265` (the envelope fields) | A tool that refuses to replay KL-11-type records until the fix is deployed, and replays per key in source-offset order |
| 7 | Compute the worst-case time for one message to be dead-lettered during a MongoDB outage, as a function of the driver timeout | The retry settings in `appsettings.json`; `GetRetryDelay` | An expression such as `3·T_timeout + 250 ms + 500 ms`, followed by an argument for pausing instead (§10.6) |
| 8 | Sketch Alternative B (per-sink consumer groups): the configuration, the DLQ topics, and what changes in `Program.cs` | `Apis/Catalog/nShop.Catalog.SyncService/Program.cs` | A deployment and configuration sketch, plus a list of new operational signals such as lag per sink |

---

## 15. Self-assessment questions

<details><summary>1. Name five sources of duplicate delivery in this pipeline.</summary>
A relay restart before the EventStoreDB checkpoint; a crash between produce and ack; the 30-second message timeout; a
consumer crash or commit failure after the handlers succeed; a retry after one sibling handler fails (§2.2).</details>

<details><summary>2. Why does the Kafka idempotent producer not make the projection exactly-once?</summary>
It only removes duplicates caused by producer retries within one producer session. A redelivery from EventStoreDB
triggers a *new* produce call, and redelivery on the consumer side is a separate hop.</details>

<details><summary>3. Why is the MongoDB product document never updated, while Elasticsearch is?</summary>
`ProductUpdatedEvent` is a subclass of `ProductCreatedEvent`. The MongoDB handler tests `is ProductCreatedEvent` first
and runs creation validation, which requires revision 0. In Elasticsearch, the misrouted branch also writes the full
document, so the result looks correct.</details>

<details><summary>4. Which MongoDB operations here are idempotent, and why do some still fail on duplicates?</summary>
`$set`, `$addToSet`, and positional `$set` are all idempotent. The failures come from the handler treating
`ModifiedCount == 0` as an error.</details>

<details><summary>5. Which is the only checkpoint that could be atomic with the read-model effect?</summary>
A per-document revision stored in the same MongoDB document and updated with a single-document conditional
update.</details>

<details><summary>6. Duplicates converge, so when does the missing revision guard actually produce wrong data?</summary>
When events are reordered (relay retry, KL-17), when there are gaps (dead-lettered events), or when the DLQ is replayed
manually out of order.</details>

<details><summary>7. How can a transient Redis error cause a permanently invalid message to be retried?</summary>
`Task.WhenAll` surfaces the exception of the first faulted task in handler order (Cache → Elasticsearch → MongoDB).
The worker therefore classifies the Redis exception and never sees MongoDB's `InvalidDataException` (KL-32).</details>

<details><summary>8. What is wrong with dead-lettering during a 10-minute MongoDB outage?</summary>
Valid messages lose their effect on the read model, and their offsets still advance, so the gaps persist with no tool
to replay them. Outages call for backpressure, not dead-lettering.</details>

<details><summary>9. What would per-sink consumer groups fix, and what would they cost?</summary>
They fix the coupling of partial failures (KL-14) and masked failures (KL-32), and allow each store to be replayed
independently. They cost 3× consumption and introduce inconsistency between the stores.</details>

<details><summary>10. Why is "ProductUpdatedEvent : ProductCreatedEvent" a modeling error even if every dispatch order is fixed?</summary>
It asserts that an update *is* a creation. Every future `is`/`as` check, generic handler registration, and AutoMapper
inheritance mapping can inherit the bug. Facts should share payload through composition, not subtyping.</details>

<details><summary>11. What must be true before enabling strict `Next` revision checks on existing data?</summary>
The stored revisions must reflect reality. Today every document has a `ProjectionRevision` of 0 or −1, so a backfill or
a rebuild from `Start` is needed first.</details>

<details><summary>12. Which existing test passes for the wrong reason, and how would you harden it?</summary>
`Mongo_failure_propagates_from_the_read_model_handler`. Give it a GUID stream ID equal to the product ID, and assert the
DLQ envelope's `exceptionType` and `failureCategory` (KL-35).</details>

---

## 16. Related topics and further reading

**In this knowledge base**

- [AI: catalog-projection](../ai/services/catalog-projection.md) (navigation) · [AI: catalog-relay](../ai/services/catalog-relay.md) · [AI: known-limitations](../ai/known-limitations.md) (KL-11…KL-17, KL-32…KL-36)
- [Topic 05: Transactional outbox](./05-transactional-outbox.md): the producer-side counterpart; see its §13.1 for a
  comparison of Catalog's relay with Inventory's outbox.
- [Topic 02: Reliable event relay](./02-reliable-event-relay.md) and [Topic 03: Kafka consumers, retry, and DLQ](./03-kafka-consumers-retry-dlq.md) (relay/consumer mechanics; read after this topic's delivery/ordering foundations).
- Operations: [CATALOG-RELAY-OPERATIONS.md](../../../Apis/Catalog/CATALOG-RELAY-OPERATIONS.md)

**External references.** These are theory; the vendor behavior cited above is marked External.

- EventStoreDB 23.10, *Persistent subscriptions*: acknowledgement, parking, checkpointing, and "Ordering is not
  guaranteed". <https://docs.kurrent.io/server/v23.10/features/persistent-subscriptions.html> (consulted 2026-12-14).
- Hohpe & Woolf, *Enterprise Integration Patterns*: Idempotent Receiver, Dead Letter Channel, Competing Consumers.
  <https://www.enterpriseintegrationpatterns.com/>
- Martin Kleppmann, *Designing Data-Intensive Applications*, chapter 11, "Stream Processing": exactly-once through
  idempotence, and committing offsets atomically with state.
- MongoDB manual: `$addToSet`, and update result counts (`nMatched` vs `nModified`).
- Elasticsearch reference: optimistic concurrency control, and `version_type=external` on the index API.
- Apache Kafka documentation: consumer configuration (`max.poll.interval.ms`, `enable.auto.commit`) and partitioning
  by key.

Only the EventStoreDB reference was re-read in this session; treat the specifics of the others as Unverified.
