# Inventory Service

> Topic: Stock balances, reservations, movements, idempotency, outbox, operation authorization · Components: `nShop.Inventory.{Api,Application,Domain,Infrastructure,Client}` · Last verified: 2026-12-15 (A4 authorization closure cleanup; Batch 1 technical/evidence clarification) · Status: Verified for source/A4-recorded evidence; Batch 1 did not rerun tests
> Related: [ConcurrencyStrategy.md](../../../../Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/ConcurrencyStrategy.md) (authoritative design note), [Inventory README](../../../../Apis/Inventory/nShop.Inventory.Api/README.md) (API contract and authentication), [data-stores](../data-stores.md), [messaging-map](../messaging-map.md)

## Responsibility and boundaries

- **Owns:** per-tenant stock for each `(warehouse, variant)` pair: on-hand and reserved quantity, the reservation
  lifecycle, an immutable movement ledger, and idempotent operation records. It publishes integration events through a
  transactional outbox.
- **Does not:** validate that a variant exists in Catalog. Inventory has no Catalog dependency, so `VariantId` is an opaque GUID.
- **Architecture:** Clean Architecture. Domain has no project references. Application references Domain and Core.
  Infrastructure references Application and Domain. Api references Application and Infrastructure. All commands and
  queries go through MediatR `IRequestHandler`s that return `InventoryResult<T>` (no exceptions for business outcomes).

## Entry points

| Entry | Location |
| --- | --- |
| Host | `Apis/Inventory/nShop.Inventory.Api/Program.cs`. JWT validation, `AddInventoryAuthorization(builder.Environment)` (startup authority validation), outbox meter, `HttpInventoryTenantContext`, `HttpInventoryActorContext`, `AddInfrastructure`, `UseAuthentication/Authorization`, and `MapGrpcService<InventoryGrpcService>().RequireAuthorization()` |
| gRPC contract | `Apis/Inventory/nShop.Inventory.Api/Protos/inventory.proto`, package `inventory`. Quantities are decimal **strings** and IDs are UUID strings. |
| gRPC service | `Apis/Inventory/nShop.Inventory.Api/InventoryGrpcService.cs`. It parses input (`ParseGuid` rejects empty GUIDs, `ParseQuantity` requires scale ≤ 3 and the supported range), sends to MediatR, then `RequireResult` → `MapError`. `ExecuteAsync` maps authorization exceptions and turns unexpected exceptions into `Internal`. |
| DI | `Apis/Inventory/nShop.Inventory.Application/DependencyInjection.cs` (MediatR, authorizer/options, open generic `AuthorizationBehavior`), `Apis/Inventory/nShop.Inventory.Api/Authorization/` (environment mapping, startup validator, Development resolver registration), `Apis/Inventory/nShop.Inventory.Infrastructure/DependencyInjection.cs` (DbContext, repositories, Kafka producer, `KafkaEventBus`, outbox publisher and hosted service) |
| Outbox worker | `Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/OutboxPublisherBackgroundService.cs`, running in the API process |
| Typed client | `Apis/Inventory/nShop.Inventory.Client/InventoryClientRegistrationExtensions.cs`: credential-neutral typed client; does not forward ambient `Authorization`; callers supply auth metadata explicitly. No service in the repo uses it; only tests do. |

### RPC → handler → error map

| RPC | Handler (`Application/Handlers/`) | Permission | Idempotency | Outbox event |
| --- | --- | --- | --- | --- |
| GetStockBalance | `GetStockBalanceQueryHandler` | `inventory.balance.read` | n/a | — |
| GetStockReservation | `GetStockReservationQueryHandler` | `inventory.reservation.read` | n/a | — |
| ReserveStock | `ReserveStockCommandHandler` | `inventory.reservation.reserve` | `ReservationRequestId` plus a unique index | `StockReservedIntegrationEvent` |
| ReleaseStockReservation | `ReleaseStockReservationCommandHandler` | `inventory.reservation.release` | **none** (KL-22) | `StockReservationReleasedIntegrationEvent` |
| FulfillStockReservation | `FulfillStockReservationCommandHandler` | `inventory.reservation.fulfill` | **none** (KL-22) | `StockReservationFulfilledIntegrationEvent` |
| ReceiveStock | `ReceiveStockCommandHandler` | `inventory.stock.receive` | `IdempotencyKey` + SHA-256 fingerprint | `StockReceivedIntegrationEvent` |
| AdjustStock | `AdjustStockCommandHandler` | `inventory.stock.adjust` | `IdempotencyKey` + fingerprint | — (KL-23) |
| ReturnStock | `ReturnStockCommandHandler` | `inventory.stock.return` | `IdempotencyKey` + fingerprint | — (KL-23) |
| TransferStock | `TransferStockCommandHandler` | `inventory.stock.transfer` | `IdempotencyKey` + fingerprint (includes `TransferId`) | — (KL-23) |

`InventoryError` → gRPC (`Apis/Inventory/nShop.Inventory.Api/InventoryGrpcService.cs`):

| `InventoryError` | gRPC status |
| --- | --- |
| `InvalidExecutionContext` | Unauthenticated |
| `InvalidTenantContext`, `PermissionDenied` | PermissionDenied |
| `AuthorizationUnavailable` | Unavailable |
| `InvalidQuantity`, `InvalidReservationRequestId`, `InvalidIdempotencyKey`, `InvalidTransfer` | InvalidArgument |
| `StockNotFound`, `ReservationNotFound` | NotFound |
| `InsufficientAvailableQuantity`, `InvalidReservationState` | FailedPrecondition |
| `IdempotencyConflict` | AlreadyExists |
| anything else | Internal |

## Domain model

| Type | Location | Invariants |
| --- | --- | --- |
| `StockBalance` | `Apis/Inventory/nShop.Inventory.Domain/StockBalance.cs` | `Available = OnHand − Reserved`. You cannot reserve more than is available, or release or fulfill more than is reserved. A movement must not leave on-hand below reserved (`ApplyMovement` `:116-140`). `Reserve` and `ReleaseReservation` return `void`; `FulfillReservation`, `Receive`, `Adjust`, `TransferIn`, `TransferOut`, and `ReceiveReturn` return a `StockMovement`. |
| `StockReservation` | `.../Domain/StockReservation.cs` | `Reserved → Released` or `Reserved → Fulfilled` only (`EnsureReserved`). The transition time must not be earlier than `CreatedAt`. |
| `StockMovement` | `.../Domain/StockMovement.cs` | Signed `QuantityChange` (non-zero). The sign is enforced by type (Receipt, TransferIn, and Return are positive; Dispatch and TransferOut are negative). `ReferenceId` is required. Persisted movements are immutable (`Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/InventoryDbContext.cs:84-88`). |
| `InventoryQuantity` | `.../Domain/InventoryQuantity.cs` | Exactly representable at scale 3, with \|value\| ≤ 999,999,999,999,999.999, matching `numeric(18,3)` |

## Execution flow: ReserveStock

```mermaid
sequenceDiagram
    participant G as InventoryGrpcService
    participant H as ReserveStockCommandHandler
    participant DB as PostgreSQL (one transaction)

    G->>H: ReserveStockCommand(requestId, wh, variant, qty)
    H->>H: Validate tenant, qty, and requestId
    H->>DB: BEGIN
    H->>DB: pg_advisory_xact_lock(hashtext(tenant), hashtext(requestId))
    H->>DB: SELECT reservation by (tenant, requestId)

    alt Existing reservation
        H-->>G: Same payload returns Success(existing)
        Note over H,DB: Different payload returns IdempotencyConflict
        Note over H,DB: Transaction rolls back on dispose
    else New reservation
        H->>DB: pg_advisory_xact_lock(hashtext(tenant), hashtext(wh:variant))
        H->>DB: SELECT stock_balances FOR UPDATE
        H->>H: balance.Reserve(qty)
        H->>H: StockReservation.Create
        H->>DB: UPDATE balance
        H->>DB: INSERT reservation
        H->>DB: INSERT outbox_messages
        H->>DB: SaveChanges
        H->>DB: COMMIT
        H-->>G: Success(reservation)
    end
```

Evidence: `Apis/Inventory/nShop.Inventory.Application/Handlers/ReserveStockCommandHandler.cs:22-92`, `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Repositories/StockReservationRepository.cs:40-48`,
`Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Repositories/StockBalanceRepository.cs:9-45`, `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Repositories/OutboxMessageRepository.cs:10-11`. Early returns never commit; disposing the
transaction rolls it back.

### Other flows (deltas from ReserveStock)

- **Receive, Adjust, Return:** operation lock `hashtext("<Op>:<key:N>")`, then look up a prior record. If one exists,
  a matching hash replays the stored balance **snapshot** (`OperationRequestFingerprint.RestoreBalance`), and a different
  hash returns `IdempotencyConflict`. Otherwise: balance lock, `FOR UPDATE`, create the balance if it is missing, mutate,
  add a movement, add the operation record, (Receive only) write to the outbox, then commit.
  See `Apis/Inventory/nShop.Inventory.Application/Handlers/ReceiveStockCommandHandler.cs` and `Apis/Inventory/nShop.Inventory.Application/OperationRequestFingerprint.cs:15-56`.
- **Transfer:** operation lock, then balance locks for both warehouses **in GUID order** to prevent deadlocks
  (`Apis/Inventory/nShop.Inventory.Application/Handlers/TransferStockCommandHandler.cs:68-75`), then source and destination `FOR UPDATE`, then the paired TransferOut and
  TransferIn movements share `TransferId` as their reference. There is no outbox event.
- **Release and Fulfill:** reservation `FOR UPDATE` first, then the balance advisory lock and balance `FOR UPDATE`, then
  the state transition (Fulfill also writes a `Dispatch` movement), then the outbox, then commit.

## Outbox publishing

| Step | Location |
| --- | --- |
| Insert inside the business transaction: `MessageId = EventId`, `EventType = FullName`, JSON payload | `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/OutboxMessage.cs:24-42` |
| Loop: when the batch is empty, wait 1 s; on error, wait 5 s | `Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/OutboxPublisherBackgroundService.cs:11-39` |
| Claim **1** due message (`ORDER BY created_at`, `FOR UPDATE SKIP LOCKED`), set a 1-minute lease, commit | `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Repositories/OutboxMessageRepository.cs:13-46`; `Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/OutboxPublisher.cs:15-28` |
| Deserialize with a whitelist of 4 types; an unknown type or bad JSON → quarantine | `Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/InventoryIntegrationEventDeserializer.cs`; `OutboxPublisher.cs:32-58` |
| `IEventBus.PublishAsync` → Kafka topic `Inventory:Kafka:Topic` (default `inventory.events`) | `OutboxPublisher.cs:63-66`; `Apis/Inventory/nShop.Inventory.Infrastructure/DependencyInjection.cs:42-50` |
| On success, set `published_at` (the update is fenced by `LeaseId`) | `OutboxMessageRepository.cs:49-68` |
| On failure: `attempt_count+1`; backoff `min(300, 2^attempts)` s; quarantine (`dead_lettered_at`) at 10 attempts | `OutboxPublisher.cs:67-106`, `:130-155`; `OutboxMessageRepository.cs:70-96` |
| Metrics: meter `nShop.Inventory.Outbox` (success, failure, retry, and quarantined counters; duration; pending, oldest-age, and quarantined gauges) | `Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/OutboxMetrics.cs` |

Delivery is **at-least-once**, and consumers must deduplicate by `EventId` (`Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/ConcurrencyStrategy.md:41-45`). The
partitioning and producer settings are described in KL-21.

Key facts verified in Phase 3:

- **Duplicate windows.** There are five ways a message can be published twice (W1–W5): a crash after produce, a failed acknowledgement, a lease re-claim, a producer retry, or a cancelled publish.
- **No per-entity ordering.** The Kafka key is the event type name, and the payload carries no sequence number.
- **Producer durability.** The bare producer config inherits librdkafka 2.15.0 defaults: `acks=all`, idempotence off, `message.timeout.ms` 300 s. The 300 s timeout exceeds the 60 s lease (KL-24).
- **Quarantine is terminal** (KL-38).
- **Nothing is ever deleted.** Published rows and idempotency records are never removed (KL-37).
- **Transaction isolation.** Transactions use the server default isolation, READ COMMITTED, because none is specified (`Persistence/InventoryDbContext.cs:72-77`).
- **The background publisher runs with tenant `Guid.Empty`.** This works because `outbox_messages` has no tenant filter.

Deep dive: [learning Topic 05](../../learning/05-transactional-outbox.md).

## Security and tenancy

- JWT bearer authentication is configured. Outside Development, `Authentication:Authority` (HTTPS) and `Authentication:Audience` are required (`Apis/Inventory/nShop.Inventory.Api/Program.cs`). Real JWT tests use a local HTTPS OIDC issuer and the actual JwtBearer pipeline.
- The tenant is taken **only** from the validated `tenant_id` claim; `HttpInventoryTenantContext` requires exactly one strict canonical 36-character hyphenated `D` GUID and returns `Guid.Empty` for missing, invalid, duplicate, whitespace-padded, or zero claims. Request payloads cannot supply or override tenant identity.
- Actor identity (`HttpInventoryActorContext.cs`) requires one explicit canonical `actor_kind` (`user`, `service`, `system`) and one non-empty mapped subject claim; missing, duplicate, unknown, or invalid identity fails closed as `Unauthenticated`.
- A4-4B operation authorization is enforced by outermost MediatR `AuthorizationBehavior` for all nine RPCs (mapping in the RPC table above). Unmapped requests fail closed. Grants require exact `ActorIdentity + TenantId + Permission`; empty grants are `PermissionDenied`, unavailable/invalid authority is `AuthorizationUnavailable` (`Unavailable`). User/Service require a tenant; System is denied before permission resolution.
- `RequireAuthorization()` still requires authentication at the gRPC endpoint. No roles, wildcards, caller bypass flags, technical-internal privileged requests, nested privileged `Send`, or notification bypasses exist.
- Environment/authority startup policy: Development→Development resolver only; IntegrationTest→test-only Test resolver; Production/Staging→Trusted required. No Trusted resolver exists, so Production and Staging/Other fail startup; Development/Test resolvers in Production fail. Missing/multiple resolvers and invalid options fail startup. Production operation authorization is **not operational**. Production blockers: AD-07, AD-11, AD-14, AD-15. Deferred capabilities: AD-12/AD-13 (resource-level authorization and service-to-tenant registry; workflows requiring ownership/assignment or service-to-tenant mapping cannot safely operate without them) and AD-10 (`TenantSystemExecutionContext`, needed only for tenant-scoped system workflows).
- Handlers still reject an empty tenant; EF global query filters and `ValidateTrackedChanges` remain tenant defense layers. Denied/unavailable requests do not reach handlers, start transactions, or create stock/movement/outbox side effects.
- Fake-auth integration tests use `InventoryTestAuthenticationHandler`; `RealJwtInventoryGrpcTests` separately cover real JWT validation/claims. Latest accepted A4 closure evidence after tenant uniqueness hardening (commit `503bd05`): UnitTests 184/184, IntegrationTests 162/162. Historical A4-4B run (commit `aeb0c340`): UnitTests 184/184, IntegrationTests 145/145. These are recorded A4 evidence, not rerun by Batch 1.

Deep dive: [learning Topic 09](../../learning/09-multitenancy-and-security.md).

## Configuration

| Key | Default | Ref |
| --- | --- | --- |
| `ConnectionStrings:inventory-db` | — (required) | `Apis/Inventory/nShop.Inventory.Infrastructure/DependencyInjection.cs:19-23` |
| `ConnectionStrings:event-bus` | — (required) | `:36-40` |
| `Inventory:Kafka:Topic` | `inventory.events` | `:42` |
| `Authentication:Authority` / `Audience` | Required outside Development | `Apis/Inventory/nShop.Inventory.Api/Program.cs:15-34`; the AppHost forwards them if they are set (`nShop.AppHost/AppHost.cs:38-48`) |

Migrations live in `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Migrations/`, with design-time factory
`InventoryDesignTimeDbContextFactory.cs`. **Nothing applies migrations at runtime** (KL-31). Only the integration tests
call `Migrate`.

## Tests

| File | Covers | Docker |
| --- | --- | --- |
| `Tests/nShop.Inventory.UnitTests/*` (184 executions; includes 126 authorization cases) | Domain invariants, handler fakes, quantity precision, fingerprints, permission map/grants/authorizer/behavior/authority policy | no |
| `Tests/nShop.Inventory.IntegrationTests/StockReservationWorkflowTests.cs` (15) | Concurrent reserve, release, and fulfill; no overselling; opposing transfers without deadlock | yes (`PostgreSqlFixture.cs`) |
| `.../StockOperationTests.cs` (22) | Idempotency replay and conflict, concurrent same-key requests, rollback, transfers | yes |
| `.../OutboxPublisherTests.cs` (13) | Restart, retry, quarantine, lease fencing, duplicate after a crash | yes |
| `.../InventoryPersistenceTests.cs` (14) | Tenant isolation, uniqueness, movement immutability | yes |
| `.../InventoryGrpcTests.cs` (46 cases; 39 methods) | Fake-auth end-to-end gRPC, operation permissions, invalid actor/tenant, startup fail-closed matrix, side-effect probes | yes |
| `.../RealJwtInventoryGrpcTests.cs` (25 cases; 14 methods) | Real signed-JWT pipeline, negative JWT cases, User/Service/System authorization, grants, unavailable resolver, cross-tenant isolation | yes |
| `.../InventoryClientIntegrationTests.cs` (1) | Credential-neutral typed client registration | yes |
| `.../TestPermissionResolverTests.cs`, `TestAuthorityPolicyTests.cs` (17) | Test authority classification, exact grants, resolver failure/call count | no |

**Gaps:** no test covers retrying Release or Fulfill (KL-22) or Kafka partitioning and ordering (KL-21). Production authorization is not active.

## Known limitations

KL-21, KL-22, KL-23, KL-24, KL-25, KL-26 (health endpoints), KL-27 (no consumer), KL-31 (no runtime migration), KL-37 (no retention), KL-38 (terminal quarantine). KL-45 is resolved for A4-4B Development/IntegrationTest operation authorization; Production activation and its authority/grant/revocation/audit blockers remain. See the V1 baseline's [Unresolved Items and Future Follow-ups](../../A4-3B-3.2-V1-Baseline-and-Authorization-Principle-Contract.md#unresolved-items-and-future-follow-ups) for D/AD follow-ups and revisit conditions.

Latest accepted A4 closure evidence (after commit `503bd05`): Unit tests (`Tests/nShop.Inventory.UnitTests`): 184/184 passed on 2026-12-15. Inventory integration tests: 162/162 passed on 2026-12-15. Historical A4-4B run (commit `aeb0c340`, before tenant uniqueness hardening): UnitTests 184/184 and IntegrationTests 145/145 passed.
The Kafka and serialization boundary checks are in `docs/knowledge-base/tools/verification/topic-05-outbox/` (7/7).
