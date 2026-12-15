# Cross-Cutting Concerns and Conventions

> Topic: Security, tenancy, observability, error handling, and code conventions · Last verified: 2026-12-15 (security/A4-4B) · Status: Verified
> Related: [known-limitations](./known-limitations.md), [inventory](./services/inventory.md#security-and-tenancy)

## Security and tenancy

| Concern | Catalog | Inventory |
| --- | --- | --- |
| Authentication | **None** (KL-03) | JWT bearer; issuer, audience, signing key, and lifetime are validated (`Apis/Inventory/nShop.Inventory.Api/Program.cs`); real JWT tests use a local OIDC issuer |
| Authorization | None | `RequireAuthorization()` at gRPC plus A4-4B operation permissions for all nine RPCs via outermost MediatR `AuthorizationBehavior`; exact Actor+Tenant+Permission grant |
| Tenant source | Request body `TenantId` on create only | `tenant_id` claim only (`HttpInventoryTenantContext.cs`); actor requires explicit `actor_kind` + subject (`HttpInventoryActorContext.cs`) |
| Tenant enforcement | None on reads or updates | Operation behavior, handler check, EF query filters, and write validation (`InventoryDbContext.cs`) |
| Service-to-service auth | n/a | Credential-neutral typed client; no ambient `Authorization` forwarding; callers supply auth metadata explicitly |
| Production authorization | n/a | **Blocked:** no Trusted resolver, grant governance, revocation, or durable audit; Production/Staging fail startup |

`nShop.Security.Abstractions` (`ActorIdentity`, `ActorKind`, `RequestExecutionContext`, `TenantExecutionContext`,
`SystemExecutionContext`) is wired into Inventory operation authorization. `TenantSystemExecutionContext` remains
deferred (AD-10), and `nShop.Tenancy.Abstractions` resolvers remain mostly unused (KL-29 updated).

Also see KL-44 (Catalog references are not validated for existence or tenant) and KL-45 (resolved for A4-4B
Development/IntegrationTest operation enforcement; Production activation remains blocked).
Deep dive: [Topic 09: multitenancy and security](../learning/09-multitenancy-and-security.md), which covers the
operation-authorization pipeline, real JWT coverage, the four Inventory tenant-enforcement layers, development
weakening, and Production blockers.

## Observability

| Concern | Implementation | Ref |
| --- | --- | --- |
| Defaults for web apps | `AddServiceDefaults`: OpenTelemetry logging, metrics (ASP.NET Core, HttpClient, runtime), tracing (ASP.NET Core, HttpClient; gRPC client instrumentation is commented out), service discovery, a standard HTTP resilience handler, and a `self` health check | `nShop.ServiceDefaults/Extensions.cs` |
| Defaults for workers | `AddAppDefaults`: the same, plus gRPC client tracing and `AlwaysOnSampler` in Development; no health checks | `nShop.AppDefaults/AppDefaultsExtensions.cs` |
| Exporter | OTLP, only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set (Aspire sets it) | both files |
| Health endpoints | `/health` and `/alive`, **Development only**; Catalog API never maps them | KL-26 |
| Custom metrics | `nShop.Inventory.Outbox` meter | `Apis/Inventory/nShop.Inventory.Infrastructure/Publishing/OutboxMetrics.cs` |
| Custom tracing / ActivitySource | None. EventStoreDB, the relay, and Kafka hops have **no trace propagation**; the Kafka headers carry no `traceparent`. | grep `ActivitySource` (no matches in `Apis/`, `Infrastructure/`) |
| Logging | Structured `ILogger` templates throughout. The relay and consumer log event ID, stream ID, topic, partition, and offset. | the relay handlers and `KafkaPullServiceWorker.cs` |

Gaps: KL-46 (no asynchronous tracing or pipeline metrics), KL-47 (outbox gauges freeze when a batch fails; runtime-confirmed), and KL-48 (health checks cover `self` only).
Deep dive: [Topic 10: observability and operations](../learning/10-observability-and-operations.md).

## Error-handling conventions

- **Catalog:** handlers return `nShop.Core.SeedWork.Results.Result`/`Result<T>`, and `CatalogApi.CreateRpcException`
  maps them to gRPC. Exception handling is inconsistent across handlers (KL-02).
- **Inventory:** handlers return `InventoryResult<T>` with an `InventoryError` enum. `InventoryGrpcService.MapError`
  maps each error to a gRPC status, and `ExecuteAsync` hides unexpected exceptions behind `Internal`. Domain methods throw
  on invariant violations; handlers check the preconditions first.
- **Background workers** (relay, Kafka consumer, outbox): a reconnect or retry loop with a fixed delay. Poison messages
  go to a terminal state (EventStoreDB park, Kafka DLQ, or outbox quarantine).

## Code conventions (observed)

- One MediatR command or query per file, with the command class, handler, response, and validator **in the same file**
  (Catalog), or separate `Commands/`, `Queries/`, and `Handlers/` folders (Inventory).
- Catalog API uses partial-class gRPC services split by area (`CatalogApi.<Area>.cs`). Inventory uses one service file.
- IDs are GUIDs. Catalog generates them with `GuidHelpers.NewGuidVersion7()` (`nShop.Shared/GuidHelpers.cs`); Inventory uses `Guid.NewGuid()`.
- Configuration validation uses `AddOptions().Validate(...).ValidateOnStart()` (relay, Kafka consumer).
- `GlobalUsings.cs` exists per project in Catalog. Nullable reference types and implicit usings are enabled.
- Operational and design rationale is documented next to the code (`CATALOG-RELAY-OPERATIONS.md`, `ConcurrencyStrategy.md`, the Inventory `README.md`).
