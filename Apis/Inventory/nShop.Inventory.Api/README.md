# Inventory API

Inventory exposes its business API through gRPC over HTTP/2. The protobuf
contract is `Protos/inventory.proto`; it covers stock balance lookup,
reservation lifecycle, receipt, adjustment, return, and transfer operations.
The `nShop.Inventory.Client` project registers a credential-neutral typed client
with service discovery; it does not forward ambient HTTP authorization headers.
Callers that require authentication must supply authorization metadata explicitly.
All business RPCs require authentication and an operation permission; tenant
identity is read only from the authenticated `tenant_id` claim and is never
accepted in a request.

Quantity fields use invariant-culture decimal strings, not floating-point
protobuf numbers. This preserves PostgreSQL `numeric(18,3)` values exactly.
UUIDs are represented as strings and timestamps as `google.protobuf.Timestamp`.

Configure the JWT authority and audience with:

- `Authentication__Authority`
- `Authentication__Audience`

In non-Development environments both values are required. The authority must
be an HTTPS issuer URL trusted by the deployment, and the audience must match
the API audience configured at that issuer. Tokens must contain a trusted
`tenant_id` claim whose value is a non-empty GUID. Inventory derives tenant
identity only from that authenticated claim; it does not accept a tenant in a
request body. Missing or malformed tenant claims are denied. The actual issuer,
audience, signing keys, and tenant-claim issuance policy must be configured and
verified with the deployment's identity provider; this repository does not
provide an identity provider.

Operation authorization is permission-based. Tokens must also contain exactly one
canonical `actor_kind` (`user`, `service`, or `system`) and one non-empty mapped
subject claim (`sub` is mapped by JwtBearer to `ClaimTypes.NameIdentifier`).
Missing, duplicate, malformed, or unsupported identity/tenant claims fail closed.
Authorization is enforced by the outermost MediatR behavior using the exact
`ActorIdentity + TenantId + Permission` grant; System actors are denied on
tenant-scoped operations. The nine operation permissions are
`inventory.balance.read`, `inventory.reservation.read`,
`inventory.reservation.reserve`, `inventory.reservation.release`,
`inventory.reservation.fulfill`, `inventory.stock.receive`,
`inventory.stock.adjust`, `inventory.stock.return`, and
`inventory.stock.transfer`.

Authorization authority is bound to the actual host environment: Development
accepts only a Development resolver (registered with no grants by default),
IntegrationTest accepts only a Test resolver (test infrastructure), and
Production/Staging require a Trusted resolver. **No Trusted resolver exists in
this repository, so Production and Staging authorization startup remains
blocked.** No production grant governance, revocation, or durable audit is
implemented; those decisions require explicit approval before Production
activation.

The RPCs are `GetStockBalance`, `ReserveStock`, `GetStockReservation`,
`ReleaseStockReservation`, `FulfillStockReservation`, `ReceiveStock`,
`AdjustStock`, `ReturnStock`, and `TransferStock`. Receive, adjust, return,
and transfer requests carry idempotency keys; reusing a key with a different
semantic payload returns gRPC `AlreadyExists`. Keys are scoped to the
authenticated tenant and operation type; reference IDs are not idempotency
keys. Repeated reservation request IDs retain the existing reservation
idempotency behavior.

The Aspire AppHost provides the `inventory-db` PostgreSQL connection and Kafka
`event-bus` connection to the API. Run `nShop.AppHost` to start the development
resources. AppHost forwards `Authentication:Authority` and
`Authentication:Audience` from its configuration to the API. For local
authenticated calls, supply those settings for a trusted identity provider;
the API remains protected when they are absent.

## Database migrations

Inventory does not apply schema migrations at API startup. Apply migrations as
an explicit development or deployment step before starting/upgrading the API.
The EF design-time factory requires `INVENTORY_DB_CONNECTION`; this prevents
EF commands from silently targeting a guessed local database.

Prerequisites: .NET 8 SDK, PostgreSQL reachable from the shell running EF
commands, and EF Core CLI 8.0.11 (`dotnet tool install --global
dotnet-ef --version 8.0.11` if it is not already installed). Start PostgreSQL
with `dotnet run --project nShop.AppHost` for the local Aspire workflow, then
use the connection details shown for the `inventory-db` resource. Set the
environment variable to that database's connection string:

```sh
export INVENTORY_DB_CONNECTION='Host=localhost;Port=<postgres-port>;Database=inventory;Username=<username>;Password=<password>'
```

To initialize a fresh database or upgrade an existing one, run from the
solution root:

```sh
dotnet ef database update \
  --project Apis/Inventory/nShop.Inventory.Infrastructure/nShop.Inventory.Infrastructure.csproj \
  --startup-project Apis/Inventory/nShop.Inventory.Infrastructure/nShop.Inventory.Infrastructure.csproj \
  --context InventoryDbContext
```

To inspect applied migrations and confirm that the EF model has no uncreated
migration:

```sh
dotnet ef migrations list \
  --project Apis/Inventory/nShop.Inventory.Infrastructure/nShop.Inventory.Infrastructure.csproj \
  --startup-project Apis/Inventory/nShop.Inventory.Infrastructure/nShop.Inventory.Infrastructure.csproj \
  --context InventoryDbContext

dotnet ef migrations has-pending-model-changes \
  --project Apis/Inventory/nShop.Inventory.Infrastructure/nShop.Inventory.Infrastructure.csproj \
  --startup-project Apis/Inventory/nShop.Inventory.Infrastructure/nShop.Inventory.Infrastructure.csproj \
  --context InventoryDbContext
```

When changing the EF model, set `INVENTORY_DB_CONNECTION` to a reachable
development database and create a migration:

```sh
dotnet ef migrations add <MigrationName> \
  --project Apis/Inventory/nShop.Inventory.Infrastructure/nShop.Inventory.Infrastructure.csproj \
  --startup-project Apis/Inventory/nShop.Inventory.Infrastructure/nShop.Inventory.Infrastructure.csproj \
  --context InventoryDbContext
```

For deployment, supply the production connection string to a controlled
release/migration job and run `dotnet ef database update` before deploying the
new API version. Do not run schema updates concurrently from every API
instance.

## Outbox operations

The publisher uses at-least-once delivery. A crash after Kafka accepts an
event but before PostgreSQL records `published_at` can cause redelivery; event
consumers should deduplicate using the stable event ID. Publishing failures
retry with bounded exponential delay and are quarantined after 10 attempts.
Invalid/unsupported stored event payloads are quarantined immediately.
Quarantined rows remain in `outbox_messages` with their payload, attempt count,
`dead_lettered_at`, and `last_error`; they are not silently deleted.

The Inventory meter is `nShop.Inventory.Outbox`. It reports pending and
quarantined counts, oldest pending age, successful/failed publish counts,
retry/quarantine counts, and publish duration. Metric instruments do not use
tenant or message identifiers as labels. Logs include event type and message
ID but never event payloads.

Metric semantics: publish success means Kafka `PublishAsync` completed;
publish failure means the Kafka publish call failed; retry means the failure
was successfully scheduled; quarantine means the message transitioned to
quarantine; and publish duration measures only the Kafka call. A PostgreSQL
failure while acknowledging a successful Kafka publish is not counted as a
Kafka failure. Pending count and oldest pending age include unpublished,
non-quarantined rows. Quarantined count is the current number of quarantined
rows.

Queue gauges are PostgreSQL snapshots held in process memory and refreshed
after publisher batches. Each API instance exports its own copy of the same
global queue snapshot; monitoring should select one instance or otherwise
deduplicate these gauges rather than summing them. Counters and duration
histograms are process-local measurements and can be aggregated across
instances.

Claims are processed sequentially with batch size 1 and a one-minute lease.
This trades some per-batch database efficiency for avoiding a queue of
claimed messages aging behind earlier publications. A publish that itself
lasts longer than one minute can still be reclaimed and delivered twice; the
lease ID fences the old publisher from updating a newer owner's row. Failure
recording also uses lease-ID fencing rather than rejecting an expired but
not-yet-replaced lease: an expired lease can only be reclaimed, and the new
claim replaces its ID atomically. This keeps late completion safe without
lease renewal while preserving at-least-once delivery.

After correcting the underlying issue, an operator can replay one quarantined
message by reviewing its error and payload, then clearing only its quarantine
state in a controlled SQL session. Replace `<message-id>` with the selected
UUID and retain the existing payload and stable event ID:

```sql
UPDATE outbox_messages
SET dead_lettered_at = NULL,
    attempt_count = 0,
    next_attempt_at = NULL,
    last_error = NULL
WHERE message_id = '<message-id>'
  AND published_at IS NULL
  AND dead_lettered_at IS NOT NULL;
```

This operation re-enables normal publisher delivery; it does not guarantee
exactly-once publication.
