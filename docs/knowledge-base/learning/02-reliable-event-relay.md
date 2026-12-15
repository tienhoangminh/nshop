# Topic 02: Reliable Event Relay (Catalog: EventStoreDB → Kafka)

> **Topic:** Transaction-log tailing from an event store to a message broker · **Difficulty:** Advanced · **Estimated study time:** 4–5 hours
> **Components:** `Apis/Catalog/nShop.Catalog.Api/Publishing/*`, `Bootstrapping/RegisterServicesExtensions.cs`, `AutoMapperProfiles/Aggregate2IntegrationEventProfile.cs`
> **Last verified:** 2026-12-14 (Batch 1 prerequisite/status clarification 2026-12-15) · **Status:** Verified for source review and recorded non-Docker Catalog tests in the 2026-12-14 Phase 3 session (42/42 cases, including 14 relay-handler tests and 5 options-test methods); vendor documentation consulted. The real-server `PersistentSubscriptionRelayIntegrationTests` was not run in that session (no Docker). This is not learner mastery or production readiness.
> **Related:** [AI: catalog-relay](../ai/services/catalog-relay.md) · [CATALOG-RELAY-OPERATIONS.md](../../../Apis/Catalog/CATALOG-RELAY-OPERATIONS.md) (the authors' runbook) · [Topic 01](./01-projection-idempotency-ordering-consistency.md) (consumer side) · [Topic 05](./05-transactional-outbox.md) (a table-outbox counterpart) · [Learning index](./README.md)

**Evidence labels.** The labels are the same as in Topics 01 and 05:

- **Test-confirmed:** asserted by a test that ran in this session. `nShop.Catalog.IntegrationTests` was run with a
  filter that selects only its non-Docker classes; 42/42 passed.
- **External:** taken from vendor documentation. The sources are the EventStoreDB 23.10 server docs, the .NET client
  v23.3 docs, and librdkafka v2.15.0 `CONFIGURATION.md`, all consulted on 2026-12-14.

---

## 1. Learning objectives

1. Explain why an event-sourced write model **does not need a separate outbox** for its own events, and why it still
   needs a **relay** to reach Kafka.
2. Describe the persistent-subscription model:
   - server-side checkpoints;
   - consumer groups;
   - the client buffer (`bufferSize`);
   - ack, nack, and park;
   - the retry counter and message timeout.
3. Trace one event through both relays, the integration relay and the projection relay. Identify every point where it
   can be acked, parked, retried, or duplicated.
4. Keep five guarantees separate, and state which ones this relay provides:
   - producer acknowledgement durability;
   - idempotent production;
   - per-key ordering;
   - consumer processing;
   - end-to-end delivery.
5. Find the timing mismatch between the EventStoreDB message timeout (30 s) and the Kafka delivery timeout (300 s), and
   explain its consequences: KL-17 reordering, and the new **KL-39**, valid events parked during a broker outage.
6. Evaluate filtered subscriptions, catch-up subscriptions, connectors, and an outbox table as alternatives.

**Mandatory prerequisites:**

- [Topic 01 §2.2 and §2.4](./01-projection-idempotency-ordering-consistency.md#22-delivery-semantics) (delivery semantics and ordering).
- [Topic 05 §2.1 and §2.7](./05-transactional-outbox.md#21-the-dual-write-problem) (the dual-write problem and duplicate windows).
- Basic event sourcing ([Topic 04](./04-event-sourcing-and-cqrs.md), or [AI: catalog-write](../ai/services/catalog-write.md)).

**Recommended background:** EventStoreDB persistent-subscription basics and Kafka producer/partition basics (this topic
teaches the repository-specific relay behavior and why it is not end-to-end ordering).

---

## 2. Fundamental concepts (tied to the repository)

### 2.1 The event store is its own outbox

In Topic 05, Inventory must write the event *next to* its state, because the state is in rows and the event is a
derived copy. In Catalog, **the event *is* the state**. A command commits exactly one thing: an append to an aggregate
stream (`Infrastructure/EventStore/nShop.Infrastructure.EventStore.EventStoreDB/EventStoreDBRepository.cs:72-111`).
There is no second write to coordinate on the command path.

The relay is therefore a **transaction-log tailer**. It reads the store's committed log (`$all`) and copies it to
Kafka. This is the same architectural role that Debezium plays for a relational outbox (Topic 05 §12), except that
here it is implemented in-process with the database's own subscription API.

### 2.2 Persistent subscriptions in one page (External, plus Observed configuration)

| Concept | Vendor semantics | nShop setting (`Publishing/EventStorePersistentSubscriptionWorker.cs:103-117`) |
| --- | --- | --- |
| Group | A named server-side cursor over a stream (here `$all`); multiple groups are independent | `catalog-integration`, `catalog-projection` (`Publishing/EventRelayOptions.cs:10-11`) |
| Start position | Used **only when the group is created** | Required configuration: `Start`, `End`, or `commit:prepare` (`EventRelayOptions.cs:20-26`, `:36-66`) |
| Checkpoint | The server periodically writes the last fully processed position to `$persistentsubscription-$all::<group>-checkpoint`. After a restart or leader change, delivery resumes from it, so "some events may be received multiple times". | `checkPointAfter` 1 s, min 1 and max 10 messages (`EventRelayOptions.cs:31-33`). Vendor defaults are 2 s, 10, and 1000. |
| Client buffer | "The number of in-flight messages this client is allowed" | `bufferSize` 10 (`EventRelayOptions.cs:30`; passed at `EventStorePersistentSubscriptionWorker.cs:66`) |
| Message timeout | Unacknowledged messages "time out on the server, the server will retry them" | 30 s (`EventRelayOptions.cs:29`) |
| Max retry count | "The maximum number of retries (due to timeout) before a message is considered to be parked" | 10 (`EventRelayOptions.cs:28`) |
| Nack actions | `Park` (put in the parked stream), `Retry` (explicitly retry), `Skip`, `Unknown` | Park for poison events, Retry for Kafka failures |
| Consumer strategy | `DispatchToSingle` fills one client's buffer, then moves to the next client in round-robin | `DispatchToSingle`, `maxSubscriberCount: 1` |
| Ordering | "Ordering is not guaranteed with persistent subscriptions due to the possibility of messages being retried" | Same (KL-17) |
| Filters | Persistent subscriptions to `$all` may have a server-side filter | **None**: every event in the database is delivered to both groups |

Vendor sources: the EventStoreDB 23.10 "Persistent subscriptions" page and the .NET client v23.3 "Persistent
subscriptions" page.

### 2.3 Five guarantees to keep apart

| Guarantee | Meaning | What the relay provides | Evidence |
| --- | --- | --- | --- |
| G1: Producer ack durability | The broker confirmed the write to the in-sync replicas | `Acks.All`, awaited before `Ack` to EventStoreDB | `Bootstrapping/RegisterServicesExtensions.cs:35-39`; handlers `:174-180` / `:131-137` |
| G2: Idempotent production | Producer retries **within one session** do not duplicate or reorder | `EnableIdempotence = true` (with librdkafka this implies `max.in.flight ≤ 5` and `retries = INT32_MAX`; External) | same |
| G3: Per-key ordering in Kafka | One aggregate's events are in one partition, in append order | **Key = stream ID** gives partition co-location. **Append order is not guaranteed** (§2.6) | `IntegrationEventRelayHandler.cs:166`; `ProjectionEventRelayHandler.cs:123` |
| G4: Consumer processing | What downstream consumers do with the messages | Out of scope here; see Topic 01 for the projection consumer and Topic 03 for consumer design | — |
| G5: End to end | Each appended event reaches Kafka at least once | **At-least-once, except for parked events.** Parked events reach Kafka **only if an operator replays them** | §2.5, §2.7 |

None of these implies another. G1 + G2 together still allow duplicates across producer sessions (D1–D3 in §2.5), and
they say nothing about order across EventStoreDB redeliveries. The authors state this distinction themselves in
`CATALOG-RELAY-OPERATIONS.md` § "Kafka producer durability".

### 2.4 Two relays, one producer

| Aspect | Integration relay (`IntegrationEventRelayHandler`) | Projection relay (`ProjectionEventRelayHandler`) |
| --- | --- | --- |
| Group / topic | `catalog-integration` → `catalog` | `catalog-projection` → `catalog-projection` |
| Payload | AutoMapper-mapped `*IntegrationEvent`, a **public contract** (`AutoMapperProfiles/Aggregate2IntegrationEventProfile.cs:7-29`) | The **raw EventStoreDB bytes** of the domain event (`ProjectionEventRelayHandler.cs:110-112`) |
| Event identity | `IntegrationEvent.EventId` is overwritten with the EventStoreDB event UUID **by reflection** on the compiler backing field (`IntegrationEventRelayHandler.cs:16`, `:153`) | `x-event-id` header = the EventStoreDB UUID |
| Headers | `x-event-id`, `event-type` | `x-event-id`, `x-stream-id`, `x-stream-revision`, `event-type` |
| Selection | 8 mapped types; 9 types explicitly excluded (ack); anything else parked (`:200-239`) | Every `ICatalogEvent` |
| Shared | Same singleton Aspire `IProducer<string,string>`; same ownership classifier; same ack/park/retry skeleton | |

Running the two relays as **independent groups** means the projection pipeline and the public contract can fail,
lag, or be replayed independently (`Publishing/CatalogEventRelayHostedService.cs:78-82`). This is a deliberate and
valuable separation of concerns.

### 2.5 Duplicate windows of the relay

| # | Window | Mechanism | Evidence |
| --- | --- | --- | --- |
| D1 | Restart or leader change | Redelivery from the last server checkpoint (here up to about 10 events, or 1 s, behind) | External; Observed settings |
| D2 | Crash between `ProduceAsync` success and `Ack` | The event is redelivered and produced again | Observed (`:174-180`) |
| D3 | `ProduceAsync` takes longer than 30 s | The server times the message out and **re-sends it while the first produce may still succeed** (§2.7) | External + Observed (KL-39) |
| D4 | Producer-internal retry | Absorbed by idempotence (G2) | External |

All duplicates carry the **same EventStoreDB event UUID** (`x-event-id`, and `EventId` for integration events), so
consumers can deduplicate. Test-confirmed: `Integration_relay_preserves_event_uuid_and_uses_stream_id_as_kafka_key`
(`Tests/nShop.Catalog.IntegrationTests/Relay/CatalogEventRelayTests.cs:30`).

### 2.6 Why per-key order is not guaranteed (KL-17, refined)

Order holds when every event of a stream is produced in append order. Three mechanisms can break that:

1. **Explicit `Nack(Retry)`** after a `ProduceException` (`IntegrationEventRelayHandler.cs:182-197`). The vendor says
   ordering is not guaranteed under retry (External).
2. **Server timeout retry** (§2.7). The message is re-sent while later events are already being delivered.
3. **Concurrent handler invocation within the 10-message client buffer.** If the .NET client invoked `eventAppeared`
   concurrently, produces for revisions *n* and *n+1* could complete in either order. **Unverified:** the client v23.3.9
   source was not available to inspect. The vendor states `bufferSize` limits in-flight messages; it does not say
   whether callbacks are serialized.

The consumer validates the stream revision header (Topic 01 §2.5), so a reordered stream is **detectable**. The
projection handlers do not act on that information (Topic 01 KL-13).

### 2.7 The timeout mismatch (new KL-39)

| Timer | Value | Owner |
| --- | --- | --- |
| EventStoreDB `messageTimeout` | **30 s** | Server (`EventRelayOptions.cs:29`) |
| EventStoreDB `maxRetryCount` | 10 retries "due to timeout" → **park** | Server (`EventRelayOptions.cs:28`) |
| librdkafka `message.timeout.ms` | **300 s** (default; not set in the configuration) | Producer (External: librdkafka 2.15.0) |
| Relay worker reconnect | 2 s after a drop | Worker (`EventRelayOptions.cs:34`) |

Consider a broker outage (Inference, built from the documented semantics above):

1. The relay calls `ProduceAsync`. librdkafka queues the message and keeps trying for up to 300 s.
2. After 30 s without an ack, EventStoreDB retries the event: it is sent again, up to the client buffer limit.
3. Each retry increments the retry counter. After 10 timeouts (about 5 minutes), **the server parks the event**, even
   though it is perfectly valid.
4. When the broker recovers, any queued produce attempts may still succeed, so the event can appear in Kafka **and** in
   the parked stream. The late `Ack`/`Nack` for a message that was already retried or parked is server-defined
   (**Unverified**).
5. Events parked this way never reach Kafka unless an operator replays the parked stream. The vendor documents a
   "Replay parked messages" operation. **The repository has no tooling or runbook step for it beyond "review parked
   events"** (`CATALOG-RELAY-OPERATIONS.md`, Broken deployment).

This is the relay's version of "an outage is not a poison message" (Topic 01 KL-33, Topic 05 KL-38). Here the cutoff
is even shorter: about 5 minutes of broker unavailability.

### 2.8 Ownership classification on `$all`

`$all` contains every stream in the database: Catalog aggregates, EventStoreDB system streams, the subscriptions' own
checkpoint streams, and any future service's events. The relay classifies each event (`IntegrationEventRelayHandler.cs:52-92`):

- `$`-prefixed stream or type → **ack** (system).
- Empty type → **park** (unclassifiable).
- Type outside `nShop.Catalog.DomainEvents.` → **ack** (another owner).
- Catalog-namespaced but unresolvable, or not `ICatalogEvent` → **park** (a Catalog bug must not be silently skipped).

Test-confirmed by the 14 relay handler tests. Because there is no server-side filter, **both groups read the entire
log**, including events they will ack immediately. That costs server read I/O and network bandwidth, and it grows with
the size of the database (Inference). A server-side event-type prefix filter would remove the system and foreign
traffic before it leaves the server, and the classifier would still be needed as defense in depth.

---

## 3. Problems the design solves

| Problem | Mechanism |
| --- | --- |
| Publishing without a dual write | Tail the committed log instead of publishing from the command handler |
| Do not lose events when Kafka is down | Ack only after Kafka confirms; otherwise nack or time out, and the server redelivers |
| Isolate the public contract from internal projections | Two independent groups and topics |
| Poison events must not block the stream | Park (`Nack(Park)`) with a logged reason |
| Unrelated `$all` traffic | The namespace ownership classifier |
| Safe cutover and replay | An explicit, required start position per group; existing groups are never reset; drift is logged (`EventStorePersistentSubscriptionWorker.cs:135-204`) |
| Stable identity for consumer deduplication | The EventStoreDB UUID propagated as `x-event-id` and `EventId` |

---

## 4. Repository implementation

| Concern | Component | Source |
| --- | --- | --- |
| Registration and validation | `AddCatalogEventRelays` (`ValidateOnStart`: both start positions are required, and the group names must be distinct) | `Publishing/CatalogEventRelayExtensions.cs:9-39` |
| Host | `CatalogEventRelayHostedService`: builds both handlers and workers, `Task.WhenAll` | `Publishing/CatalogEventRelayHostedService.cs:36-83` |
| Subscription lifecycle | `EventStorePersistentSubscriptionWorker.RunAsync`: ensure the group, subscribe, wait for a drop, reconnect after 2 s | `Publishing/EventStorePersistentSubscriptionWorker.cs:34-97` |
| Group creation | `EnsureSubscriptionGroupAsync`: create, or on `AlreadyExists` log drift and the checkpoint without changing anything | `:99-133`, `:135-204` |
| Start position parsing | `EventRelayOptions.TryParseStartPosition` (`Start` / `End` / `commit:prepare` with commit ≥ prepare) | `Publishing/EventRelayOptions.cs:36-66` |
| Integration relay | `IntegrationEventRelayHandler.HandleEventAsync` | `Publishing/IntegrationEventRelayHandler.cs:45-198` |
| Projection relay | `ProjectionEventRelayHandler.HandleEventAsync` | `Publishing/ProjectionEventRelayHandler.cs:37-155` |
| Testing seam | `IPersistentSubscriptionContext` (ack/nack abstraction) | `Publishing/IPersistentSubscriptionContext.cs` |
| Producer | Aspire `AddKafkaProducer<string,string>("event-bus")`, `Acks.All`, `EnableIdempotence` | `Bootstrapping/RegisterServicesExtensions.cs:35-39` |

All paths above are relative to `Apis/Catalog/nShop.Catalog.Api/`.

---

## 5. Important source references

- Subscribe call and drop handling: `EventStorePersistentSubscriptionWorker.cs:47-72`. Reconnect delay: `:87`.
- Subscription settings: `EventStorePersistentSubscriptionWorker.cs:103-117`. Create: `:121`. Existing-group handling: `:124-133`.
- Produce, then ack: `IntegrationEventRelayHandler.cs:174-180`; `ProjectionEventRelayHandler.cs:131-137`.
- Retry nacks: `IntegrationEventRelayHandler.cs:182-197`; `ProjectionEventRelayHandler.cs:139-154`.
- Reflection overwrite of `EventId`: `IntegrationEventRelayHandler.cs:16`, `:153`.
- Development configuration using `Start` for both groups: `Apis/Catalog/nShop.Catalog.Api/appsettings.Development.json`; the AppHost does the same (`nShop.AppHost/AppHost.cs:30-33`).

---

## 6. Step-by-step execution flows

### 6.1 One event through both relays

```mermaid
sequenceDiagram
  participant H as Command handler
  participant ES as EventStoreDB
  participant GI as group catalog-integration
  participant GP as group catalog-projection
  participant RI as IntegrationEventRelayHandler
  participant RP as ProjectionEventRelayHandler
  participant K as Kafka (shared idempotent producer)
  H->>ES: append ProductPublishedEvent (stream id, revision n)
  ES->>GI: deliver (in-flight ≤ 10)
  ES->>GP: deliver (in-flight ≤ 10)
  GI->>RI: eventAppeared
  RI->>RI: classify → deserialize → map → set EventId := ES UUID
  RI->>K: ProduceAsync("catalog", key=id, headers x-event-id,event-type)
  K-->>RI: delivery report (acks=all)
  RI->>GI: Ack
  GP->>RP: eventAppeared
  RP->>RP: classify → validate JSON
  RP->>K: ProduceAsync("catalog-projection", key=id, headers incl. revision)
  K-->>RP: delivery report
  RP->>GP: Ack
  Note over ES,GP: server checkpoints each group periodically (≥1 s, ≤10 msgs)
```

### 6.2 Startup, cutover, and restart

1. `ValidateOnStart` rejects a missing or invalid start position before the host starts (Test-confirmed:
   `Relay_configuration_requires_independent_start_positions`, `Tests/nShop.Catalog.IntegrationTests/Relay/EventRelayOptionsTests.cs:45`).
2. `CreateToAllAsync(group, settings)` creates the group, and its start position takes effect.
3. When the group already exists, the worker fetches its info and logs any differences in 13 settings plus the last
   checkpoint, but **never updates the group** (`:135-204`). A configuration change therefore has no effect until the
   group is deleted, which also discards the checkpoint.
4. The worker subscribes and blocks until the subscription drops, then reconnects after 2 s (`:34-97`).

**First deployment with `Start`** replays all of history to both topics. On the `catalog` topic, that means
**re-publishing every historical integration event** to external consumers. The runbook calls this out explicitly
("can republish old integration events and cause downstream side effects").

### 6.3 Kafka outage timeline (KL-39 and KL-17 combined; Inference from the documented semantics)

| t | Relay | EventStoreDB server | Kafka |
| --- | --- | --- | --- |
| 0 | `ProduceAsync(e_n)` queued in librdkafka | e_n in flight (retry 0) | down |
| 30 s | still awaiting | timeout → retry e_n (retry 1); later events keep flowing up to the buffer limit | down |
| … | each redelivery produces again (another queued copy) | retry 2…10 | down |
| ~300 s | the first `ProduceAsync` fails (`Local_MsgTimedOut`) → `Nack(Retry)` | retries exceed 10 → **e_n parked** | down |
| recovery | queued copies that had not yet timed out may be delivered | parked e_n is not resent unless replayed | e_n present 0..k times; later revisions may precede it |

---

## 7. Design patterns and principles

| Pattern | Where | Note |
| --- | --- | --- |
| **Transaction log tailing** (a polling publisher alternative) | Persistent subscription on `$all` | The event store's log is the outbox |
| **Competing consumers** (disabled) | `maxSubscriberCount: 1`, `DispatchToSingle` | A deliberate choice of order over parallelism; a second instance cannot join (Inference) |
| **Guaranteed delivery + Dead Letter Channel** | Ack after produce; park | Parked stream = DLQ |
| **Anti-corruption layer / published language** | Integration relay mapping | The public contract is separated from domain events |
| **Explicit configuration over implicit defaults** | Required start positions | Forces an operator decision on replay vs skip |
| **Seam for testability** | `IPersistentSubscriptionContext` | All 14 handler tests run without a server |
| **Fail-safe classification** | Park on unknown Catalog types; ack on foreign types | Distinguishes "not mine" from "mine but broken" |

---

## 8. Architectural decisions and trade-offs

| Decision | Rationale (documented / *inferred*) | Trade-off |
| --- | --- | --- |
| Persistent (server-side) subscription rather than catch-up | *The server keeps the checkpoint, so the relay is stateless* | The vendor says ordering is not guaranteed; checkpoints are periodic, so duplicates occur (D1) |
| Subscribe to `$all` without a filter | Stream IDs are bare GUIDs (no category prefix, `nShop.Core/DefaultStreamNameMapper.cs`), so there is no `$ce-` stream to subscribe to | Both groups read every event in the database (§2.8) |
| Namespace-based ownership | No custom metadata exists on legacy events (runbook § "Event ownership") | Renaming the namespace breaks ownership (KL-05) |
| Ack only after the Kafka delivery report | At-least-once delivery | Throughput limited by produce latency × in-flight count; duplicates on crash |
| Explicit producer `acks=all` + idempotence | Durability; no producer-retry duplicates | Still at-least-once end to end |
| Two groups | Independent failure domains | Two full reads of `$all`; two parked streams to watch |
| Never update an existing group | Protect checkpoints from accidental resets | Settings changes need a new group (runbook) |
| Message timeout 30 s with the default Kafka timeout 300 s | *Vendor default timeout, library default delivery timeout* (Inference) | KL-39: outages longer than about 5 min park valid events; reordering |
| Integration `EventId` set by reflection | Reuse the `IntegrationEvent` base without changing its API | Couples to the compiler-generated field name `<EventId>k__BackingField`. If it changes, `SetValue` silently does nothing (the field is null-conditional at `:153`), and `EventId` becomes a random v7 that is **different on every redelivery**, breaking consumer deduplication. Today a test protects this (Test-confirmed). |

---

## 9. What the implementation does well

1. **No dual write anywhere on the command path.** It is the cleanest possible publication model for an event-sourced
   service.
2. **The acknowledgement order is correct:** produce, then delivery report, then ack. Test-confirmed:
   `Integration_relay_nacks_with_retry_when_kafka_produce_fails` (`CatalogEventRelayTests.cs:90`) and
   `Projection_relay_nacks_with_retry_when_kafka_fails` (`:369`).
3. **Thorough poison classification.** It distinguishes system, foreign, broken, and intentionally excluded events,
   and every branch is tested.
4. **Operational safety by design.** Start positions are required, groups are never reset, drift is logged, and there
   is a written runbook covering first deployment, restart, replay, delete/recreate, and broken deployment. Many
   production relays lack exactly this.
5. **Stable event identity across duplicates** for both topics.
6. **Separate public and internal contracts**, with independent groups.
7. **Good test seams.** Every decision branch runs without EventStoreDB or Kafka. There is a real-server test as well,
   though it was not run here.

---

## 10. What could be improved

### 10.1 KL-39 (new): server timeout shorter than the Kafka delivery timeout
- **Evidence:** §2.7.
- **Impact:** an outage of about 5 minutes or longer **parks valid events**, and recovery needs a manual replay. It
  also adds duplicates and reordering.
- **Options:**
  - Set `message.timeout.ms` (Kafka) **below** the EventStoreDB `messageTimeout`, for example 20 s vs 30 s, so the relay
    nacks before the server times out. Or raise `messageTimeout`.
  - On `ProduceException`, stop the subscription (back off) instead of nacking, so in-flight events wait.
  - Add a parked-message replay step to the runbook.
- **Confidence:** High for the configuration (Observed) and for the vendor semantics (External). The outage sequence is
  an Inference and is not reproduced.

### 10.2 KL-17 (refined): ordering
- Three mechanisms (§2.6). Concurrency within the client buffer is Unverified.
- **Options:**
  - `bufferSize: 1` gives strictly one in-flight event per group, at the cost of throughput.
  - Or a catch-up subscription with a client-side checkpoint (the vendor's recommendation when ordering matters).
  - Consumers must use `x-stream-revision` (Topic 01 §10.2).

### 10.3 No server-side filter (performance; Inference)
- Add an event-type prefix filter (`nShop.Catalog.DomainEvents.`) when creating the group. Existing groups would need to
  be recreated, following the runbook.

### 10.4 Single active relay instance per group
- With `maxSubscriberCount: 1`, a second Catalog API replica cannot join. Its worker logs errors and keeps retrying
  every 2 s, which makes it an implicit hot standby (Inference: the exact server response was not observed). That is
  acceptable, but it should be documented and monitored.

### 10.5 Reflection-based `EventId` propagation
- Replace it with a constructor overload (`IntegrationEvent(Guid eventId, DateTime timestamp)` already exists in
  `nShop.Core/IntegrationEvent/IntegrationEvent.cs:17`) used in the mapping, which removes the fragile backing-field
  dependency.

### 10.6 Observability gaps
- There are no metrics for relay lag, parked count, or produce latency. Only logs exist (see [Topic 10](./10-observability-and-operations.md)).

### 10.7 Test environment mismatch
- The real-server test uses `kurrentplatform/kurrentdb:25.1`
  (`Tests/nShop.Catalog.IntegrationTests/Relay/PersistentSubscriptionRelayIntegrationTests.cs:29`), while the
  AppHost runs `eventstore/eventstore:23.10.1-jammy`. Subscription semantics are tested on a newer major version than
  the one used in development.

---

## 11. Failure scenarios and edge cases

| # | Scenario | Behavior | Status |
| --- | --- | --- | --- |
| R1 | Kafka transient error (< 30 s) | `ProduceException` → `Nack(Retry)` → redelivered | Test-confirmed (nack branch); redelivery is External |
| R2 | Kafka outage longer than about 5 min | Valid events parked (KL-39) | Inference + External |
| R3 | Malformed or unknown Catalog event | Parked; the rest continues | Test-confirmed |
| R4 | Foreign or system event | Acked | Test-confirmed |
| R5 | Relay crashes after produce | Duplicate with the same UUID | Observed + External |
| R6 | EventStoreDB leader change | The group reloads from its last checkpoint, causing duplicates | External |
| R7 | Settings change in configuration | Drift logged; no effect | Observed |
| R8 | Group deleted | The checkpoint is lost; on recreation the start position applies (replay or skip) | Runbook + External |
| R9 | Second API instance | Cannot join (`maxSubscriberCount: 1`); retries every 2 s | Inference |
| R10 | Shutdown during produce | Cancellation → generic catch → `Nack(Retry)` on a disposing subscription | Observed path; server outcome Unverified |
| R11 | AutoMapper mapping throws | Parked as "Mapping failure" | Observed (`:120-131`) |
| R12 | A new domain event type added without a mapping or exclusion | **Parked** by the integration relay; relayed by the projection relay | Observed (`:144-147`) |

---

## 12. Alternative designs

| Alternative | Benefits | Costs | Prefer when |
| --- | --- | --- | --- |
| **A. Current:** persistent subscription on `$all`, ack after produce | Stateless relay; server checkpoints; built-in park | No ordering guarantee; periodic checkpoints; timeout coupling | Moderate volume, ordering tolerated or enforced downstream |
| **B. Catch-up subscription + checkpoint stored by the relay** | **Ordered** delivery; the relay controls exactly when progress is committed | The relay must store its checkpoint (in the store, or in Kafka through a transactional producer) and handle leadership/single-instance itself | Per-aggregate order is required (the vendor recommends this) |
| **C. Filtered persistent subscription** | Same as A with far less traffic | Recreate the groups | A cheap improvement to A |
| **D. Kafka Connect source connector for EventStoreDB** | No custom code | A connector platform to operate; less control over classification and mapping | The organization already runs Connect |
| **E. Publish from the command handler (dual write)** | Lowest latency | Lost or phantom events (Topic 05 §2.1) | Never, for business events |
| **F. Integration events written as their own stream** | The public contract is persisted and versioned in the store | More writes; event duplication | Many external consumers need a long-lived replay |

---

## 13. Cross-topic connections

- **Topic 05 §13.1** compares this relay with Inventory's table outbox. Here the checkpoint is server-side and periodic;
  there it is per row. Here there is a single active publisher per group; there, competing publishers use leases.
- **Topic 01** is the consumer of `catalog-projection`. It receives D1–D3 duplicates (deduplicated only for root
  creation) and KL-17 reordering (not guarded, KL-13).
- **Topic 03** covers consumer design. **Topic 04** covers why the event store can serve as the outbox.
- **Shared lesson** (KL-33, KL-38, KL-39): all three pipelines turn sustained outages into terminal states (DLQ,
  quarantine, park) on fixed budgets.

---

## 14. Real-world engineering lessons

1. **An event store removes the dual write, not the relay problem.** Delivery, ordering, and duplicates still have to be
   designed.
2. **Align your timeouts.** An upstream redelivery timer must be **longer** than the downstream delivery timeout, or the
   upstream will redeliver and eventually park work that is still in flight.
3. **Keep the five guarantees (G1–G5) separate.** `acks=all` + idempotence is often mistaken for "exactly once"; it is
   neither ordered under redelivery nor deduplicated across sessions.
4. **Make replay a deliberate operator decision.** The required start position and the never-reset policy are worth
   copying.
5. **Classify "not mine" vs "mine but broken"** when you tail a shared log.
6. **Avoid reflection on compiler-generated members** for correctness-critical behavior.

---

## 15. Practical exercises

| # | Exercise | Hints | Expected outcome |
| --- | --- | --- | --- |
| 1 | Run `dotnet test Tests/nShop.Catalog.IntegrationTests --filter FullyQualifiedName~CatalogEventRelayTests` with the isolated `nuget.config`, and map each test to a row of §2.8 | `CatalogEventRelayTests.cs` | A complete decision table with test names |
| 2 | With Docker, run `PersistentSubscriptionRelayIntegrationTests`, then extend it: make the fake producer delay 40 s and observe the server retry count | `PersistentSubscriptionRelayIntegrationTests.cs:26`; `TestEventHelper.cs` | Evidence for or against KL-39 |
| 3 | Determine experimentally whether the v23.3.9 client invokes `eventAppeared` concurrently (log thread and timestamp per call with `bufferSize` 10) | `EventStorePersistentSubscriptionWorker.cs:47-66` | Resolves the Unverified part of KL-17 |
| 4 | Design the filtered-subscription migration: new group names, start positions, and runbook steps | `CATALOG-RELAY-OPERATIONS.md`; `:103-121` | A safe cutover plan with no lost or replayed integration events |
| 5 | Replace the reflection `EventId` overwrite with a constructor-based mapping; list the affected integration event classes | `IntegrationEventRelayHandler.cs:16`, `:153`; `Aggregate2IntegrationEventProfile.cs` | A refactoring plan plus the test that guards it |
| 6 | Compute the maximum redelivery window after a crash given `checkPointAfter=1s`, bounds 1/10, and `bufferSize` 10 | §2.2 | An upper bound in events and seconds, with assumptions stated |
| 7 | Sketch Alternative B (catch-up + Kafka-transactional checkpoint): where is the checkpoint stored, and how is single-instance enforced? | §12 | A design with its failure modes |

---

## 16. Self-assessment questions

<details><summary>1. Why does Catalog not need an outbox table?</summary>The append to the stream is the only write; the log itself is the outbox, and the relay tails it.</details>
<details><summary>2. Which guarantees do acks=all and idempotence provide, and which do they not?</summary>Broker-confirmed durability, and no duplicates or reordering from producer retries within one session. They do not prevent duplicates from EventStoreDB redelivery, and they do not guarantee order across server retries.</details>
<details><summary>3. Name three ways one stream's events can be produced out of order.</summary>An explicit Nack(Retry); a server timeout retry; and, if the client invokes handlers concurrently, produces completing in a different order (Unverified).</details>
<details><summary>4. What happens to a valid event when Kafka is down for 10 minutes?</summary>It is retried on every 30 s timeout and parked after 10 retries; it needs a manual replay (KL-39).</details>
<details><summary>5. Why does changing MessageTimeoutSeconds in configuration not change behavior?</summary>Existing groups are never updated; drift is only logged.</details>
<details><summary>6. What is the risk of the reflection-based EventId overwrite?</summary>If the backing field name changes, the overwrite silently does nothing, and EventId differs on every redelivery, breaking deduplication.</details>
<details><summary>7. Why does the relay park unknown Catalog types instead of acking them?</summary>A Catalog event that cannot be relayed is a bug; acking it would silently lose it.</details>
<details><summary>8. What does deploying a new group with Start do to the catalog topic?</summary>It republishes all historical integration events to external consumers.</details>
<details><summary>9. When would you replace this with a catch-up subscription?</summary>When strict per-aggregate ordering is required and you can manage the checkpoint and a single active instance yourself.</details>

---

## 17. Related topics and further reading

- [Topic 01](./01-projection-idempotency-ordering-consistency.md) · [Topic 05](./05-transactional-outbox.md) · [Topic 03](./03-kafka-consumers-retry-dlq.md) · [Topic 04](./04-event-sourcing-and-cqrs.md) · [AI: catalog-relay](../ai/services/catalog-relay.md) · KL-05, KL-09, KL-17, KL-39
- EventStoreDB 23.10, *Persistent subscriptions*: <https://docs.kurrent.io/server/v23.10/features/persistent-subscriptions.html>
- EventStoreDB .NET client v23.3, *Persistent subscriptions* (settings table, Nack actions, `bufferSize`): <https://docs.kurrent.io/clients/dotnet/legacy/v23.3/persistent-subscriptions.html>
- librdkafka v2.15.0 `CONFIGURATION.md` (`enable.idempotence`, `message.timeout.ms`)
- Chris Richardson, *Microservices Patterns*, "Transaction log tailing"
