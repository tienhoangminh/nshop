# Topic 09: Multitenancy and Security

> **Topic:** How tenant identity is established, propagated, and enforced, and where it is not · **Difficulty:** Intermediate · **Estimated study time:** 2–3 hours
> **Components:** Inventory API (JWT, actor/tenant context, MediatR authorization behavior, `InventoryDbContext`), credential-neutral Inventory client, Catalog API and read paths, AppHost and Aspire resources, `nShop.Security.Abstractions`, `nShop.Tenancy.Abstractions`
> **Last verified:** 2026-12-15 · **Status:** Verified for A4-4B implementation (commit `aeb0c340`) and tenant-claim uniqueness hardening (commit `503bd05`). Latest accepted recorded A4 closure evidence: Inventory UnitTests 184/184 and IntegrationTests 162/162 (including Docker/Testcontainers); historical A4-4B run: 184/184 and 145/145. Batch 1 did not rerun these tests. Production operation authorization remains blocked.
> **Related:** [AI cross-cutting](../ai/cross-cutting.md#security-and-tenancy) (summary table) · [AI inventory](../ai/services/inventory.md#security-and-tenancy) · [A4 V1 baseline](../A4-3B-3.2-V1-Baseline-and-Authorization-Principle-Contract.md) · [A4 decision register](../A4-3B-3.3-Decision-Register.md) · [Topic 06](./06-concurrency-control.md) (tenant-scoped locks) · [Topic 07](./07-idempotent-apis.md) (tenant-scoped idempotency keys) · [Learning index](./README.md)

---

## 1. Learning objectives

1. Explain the three questions of multitenant security: **who is calling** (authentication), **which tenant they act
   for** (tenant resolution), and **what data they may touch** (enforcement).
2. Trace Inventory's defense in depth from the JWT claim to the database row, and name which layer stops which class
   of bug.
3. Explain why Catalog, as written, cannot be multitenant-safe, and which design changes it would need.
4. Distinguish "secure by configuration" (fail-fast startup checks) from "secure by default", and find where the
   development configuration deliberately weakens security.
5. Separate implemented A4-4B operation authorization from unresolved Production authority/grant decisions and deferred resource-level/system decisions.

**Mandatory prerequisites:** basic OAuth2/JWT knowledge and EF Core query filters.

**Recommended background:** Topics 06, 07, and 08 (locks, idempotency, and architecture boundaries); tenant onboarding,
OAuth2/OIDC flows, and broader SaaS isolation are background/future topics not implemented in current nShop.

---

## 2. Fundamental concepts

### 2.1 Tenant identity must come from a trusted source

A tenant ID in a request body is **attacker-controlled**. A tenant ID in a validated token claim is **issuer-controlled**.
The two bounded contexts take opposite positions:

| Concern | Inventory | Catalog |
| --- | --- | --- |
| Authentication | JWT bearer: issuer, audience, signing key, lifetime, signed tokens, and expiry required (`Apis/Inventory/nShop.Inventory.Api/Program.cs`) | **None.** No authentication middleware and no `RequireAuthorization` (`Apis/Catalog/nShop.Catalog.Api/Program.cs`) |
| Authorization | Authentication plus A4-4B operation permissions: nine exact request→permission mappings enforced by outermost MediatR `AuthorizationBehavior` (`Apis/Inventory/nShop.Inventory.Application/Authorization/AuthorizationBehavior.cs`, `InventoryRequestAuthorizationMap.cs`) | None |
| Tenant source | `tenant_id` claim only (`Apis/Inventory/nShop.Inventory.Api/Tenancy/HttpInventoryTenantContext.cs`); requires exactly one strict canonical non-zero GUID claim; actor requires one canonical `actor_kind` and one mapped subject (`HttpInventoryActorContext.cs`) | Request body, on create only (`Apis/Catalog/nShop.Catalog.Api/CatalogApi.Product.cs`, `CatalogApi.Category.cs`) |
| Enforcement | Operation permission plus tenant defense layers (§2.2) | None on any read, update, publish, or search path (§2.4) |

**Observed.** The Inventory README states the contract explicitly: tenant identity is never accepted in a request
and the actor requires explicit canonical claims (`Apis/Inventory/nShop.Inventory.Api/README.md`).

### 2.2 Inventory: defense in depth

```mermaid
flowchart LR
  T[JWT] -->|JwtBearer validates signature, iss, aud, exp| P[ClaimsPrincipal]
  P -->|HttpInventoryActorContext: one actor_kind + one subject| A[ActorIdentity]
  P -->|HttpInventoryTenantContext: tenant_id claim or Guid.Empty| C[IInventoryTenantContext]
  A --> Z[Operation permission: MediatR AuthorizationBehavior + exact Actor+Tenant+Permission grant]
  C --> Z
  Z --> H[Layer 1: handler guard HasValidTenant → PermissionDenied]
  C --> R[Layer 2: explicit tenant predicates in every repository query, raw SQL included]
  C --> F[Layer 3: EF global query filters on 4 entities]
  C --> W[Layer 4: SaveChanges rejects writes whose TenantId differs from the context]
  K[Composite keys start with tenant_id] -.-> R
```

| Layer | Mechanism | Stops | Evidence |
| --- | --- | --- | --- |
| Operation | Outermost `AuthorizationBehavior` maps the exact CLR request type to one of nine permissions; requires a valid actor and tenant; rejects System; exact Actor + Tenant + Permission grant; deny/unavailable fail closed | Missing operation permission, unmapped requests, wrong actor/tenant grants, System actors, unavailable authority | `Apis/Inventory/nShop.Inventory.Application/Authorization/AuthorizationBehavior.cs`; `InventoryAuthorizer.cs`; `InventoryRequestAuthorizationMap.cs` |
| 0 | Missing or malformed claim → `Guid.Empty`; never throws | Ambiguity: "no tenant" has exactly one representation | `Apis/Inventory/nShop.Inventory.Api/Tenancy/HttpInventoryTenantContext.cs` |
| 1 | Every handler checks `HasValidTenant` first; failure maps to gRPC `PermissionDenied` | Authenticated principals without a tenant | `Apis/Inventory/nShop.Inventory.Application/Handlers/InventoryHandler.cs:9-19`; `Apis/Inventory/nShop.Inventory.Api/InventoryGrpcService.cs:193-194` |
| 2 | Repositories pass `TenantId` explicitly, including in `FOR UPDATE` raw SQL and advisory-lock keys | Logic that forgets the filter; raw SQL | `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Repositories/StockBalanceRepository.cs:32-45`; `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Repositories/StockReservationRepository.cs:17-27` |
| 3 | `HasQueryFilter(e => e.TenantId == _tenantContext.TenantId)` on balances, reservations, movements, and idempotency records | A future query that omits the predicate | `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/InventoryDbContext.cs:29-36` |
| 4 | `ValidateTrackedChanges` on every `SaveChanges` overload: an empty context or a mismatched entity tenant throws. Movements are also immutable. It inspects only **tracked** entries, so set-based writes (`ExecuteUpdate`/`ExecuteDelete`, `ExecuteSql`) bypass it. | Cross-tenant writes through the change tracker; a background caller with no tenant writing tenant data | `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/InventoryDbContext.cs:79-106` |
| Schema | Composite primary keys and unique indexes lead with `tenant_id` | Cross-tenant collisions of natural keys (request IDs, idempotency keys) | `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Configurations/StockReservationConfiguration.cs:18-19` |

**Subtleties (Observed unless marked):**

- **Raw SQL inventory (complete list, Observed).** There are exactly three `FromSqlInterpolated` queries and three
  `ExecuteSqlInterpolatedAsync` calls in Inventory, and no `IgnoreQueryFilters` anywhere:

  | Raw SQL | Entity | Explicit tenant predicate | EF global filter |
  | --- | --- | --- | --- |
  | Balance `FOR UPDATE` (`Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Repositories/StockBalanceRepository.cs:37-45`) | `StockBalance` | Yes, `tenant_id = {tenantId}` | Yes (composed; see next bullet) |
  | Reservation `FOR UPDATE` (`Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Repositories/StockReservationRepository.cs:21-28`) | `StockReservation` | Yes | Yes (composed) |
  | Outbox claim `FOR UPDATE SKIP LOCKED` (`Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Repositories/OutboxMessageRepository.cs:26-37`) | `OutboxMessage` | No (deliberately cross-tenant) | None defined |
  | Three advisory locks (`StockBalanceRepository.cs:15-17`, `StockReservationRepository.cs:45-47`, `InventoryOperationRequestRepository.cs:16-18`) | none | Tenant is the first lock key | Not applicable (`ExecuteSql` is never filtered) |

  So the security boundary for raw SQL rests on the **explicit** predicates; the global filter is a second layer only
  for the two entity-typed `FromSql` queries.
- **`FromSqlInterpolated` global-filter composition is Inferred/External.** EF documents that it treats a `FromSql`
  query as a subquery and composes LINQ over it; model-level filters may therefore double-filter, but the EF
  query-filter page does not state the `FromSql` case explicitly. The cross-tenant `FOR UPDATE` test
  `StockBalanceGetForUpdate_DoesNotExposeOrChangeAnotherTenantsRow`
  (`Tests/nShop.Inventory.IntegrationTests/InventoryPersistenceTests.cs:215`) passes the same tenant explicitly to
  the context and repository query; it proves the cross-tenant row is not exposed/changed, **not** that EF's global
  query filter composed over `FromSqlInterpolated` in isolation. Even if the filter is not composed, the explicit
  `tenant_id = {tenantId}` predicate (where `tenantId` is the handler's `TenantId`, i.e. the claim) confines the lock.
- **Set-based writes bypass layer 4 (Observed).** `ExecuteUpdateAsync` is used only on `OutboxMessages`
  (`Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Repositories/OutboxMessageRepository.cs:55-66`,
    `:80-94`), which has no tenant. A future `ExecuteUpdate` on a tenant-owned entity would still be confined by the
  global filter (it translates the filtered query) but would skip `ValidateTrackedChanges`. **Inference:** a review
  rule "no `ExecuteUpdate`/`ExecuteSql` on tenant-owned tables without an explicit tenant predicate" closes that gap.
- **`ExecuteSqlInterpolatedAsync` is not filtered.** It is used only for advisory locks, whose keys include the tenant
  (`hashtext(tenant)` as the first key), so tenants cannot block each other except through 32-bit hash collisions.
  **Inference:** a collision causes only extra waiting. In the worst case, a collision between locks of different
  levels could invert lock order and trigger PostgreSQL's deadlock detector (one transaction aborts → gRPC
  `Internal`). This is extremely improbable and not observed.
- **The outbox is deliberately tenant-agnostic.** `OutboxMessage` has no `TenantId` and no filter, so the background
  publisher, whose tenant context resolves to `Guid.Empty` because there is no `HttpContext`, can claim every tenant's
  messages. It writes only outbox rows, which layer 4 does not check. The integration events carry `TenantId` in the
  payload (`Apis/Inventory/nShop.Inventory.Application/IntegrationEvents/StockReservedIntegrationEvent.cs:27`), so
  `inventory.events` is a **shared multi-tenant topic** and every consumer must filter by tenant.
- **Error mapping hides internals.** Unknown exceptions become `Internal` with a generic message
  (`Apis/Inventory/nShop.Inventory.Api/InventoryGrpcService.cs:171-175`), and validation errors return only enum names
  (`:199-203`).

**Tests (2026-12-15):** latest accepted A4 closure evidence after tenant-claim uniqueness hardening (commit `503bd05`) is `nShop.Inventory.UnitTests` 184/184 and `nShop.Inventory.IntegrationTests` 162/162 passed (including the Docker/Testcontainers suite). Historical A4-4B run (commit `aeb0c340`): UnitTests 184/184 and IntegrationTests 145/145 passed. The fake-auth `InventoryGrpcTests` use the header-driven
`InventoryTestAuthenticationHandler`; the separate `RealJwtInventoryGrpcTests` exercise the real JwtBearer pipeline
against a local HTTPS OIDC issuer and cover signature/issuer/audience/lifetime failures, deterministic `sub` mapping,
missing/unknown actor claims, missing/invalid tenant, permission denial, unavailable resolver, System denial, and
cross-tenant `NotFound`. Handler/transaction probes verify denied or unavailable requests do not reach handlers,
start transactions, or create stock/movement/outbox side effects. Authorization unit tests cover exact mappings,
grant matching, fail-closed decisions, retries/timeouts, and context validation. Production activation remains
blocked by the authority/grant governance decisions listed in §2.5.

### 2.3 Fail-fast configuration vs development defaults

**Observed:** outside Development, startup throws when `Authority` or `Audience` is missing
(`Apis/Inventory/nShop.Inventory.Api/Program.cs:19-27`). In **every** environment, a configured `Authority` that is not
an absolute HTTPS URL also throws (`Apis/Inventory/nShop.Inventory.Api/Program.cs:29-34`; this check is not gated on
the environment). `RequireHttpsMetadata` is not set, so JwtBearer keeps its default (`true`) and refuses to fetch
discovery metadata over HTTP. `ValidIssuer` is not set either: with an `Authority`, the issuer and signing keys come
from the authority's discovery document (Vendor Documented, ASP.NET Core JwtBearer). Startup checks are covered by
the named host tests in `InventoryGrpcTests` (run 2026-12-15; see header). This is **secure-by-configuration**:
a misdeployment cannot silently run without an issuer.

**In Development the presence checks are skipped** (`DevelopmentStartupAllowsMissingJwtConfiguration`). That test
proves only that the host starts; it says nothing about whether real requests can authenticate. Separately, the A4-4B
startup tests prove Development starts only with a Development resolver and that Production/Staging fail closed.

**Inference** (from Microsoft.IdentityModel behavior; not runtime-confirmed): with no `Authority` there is no
metadata endpoint and no signing key, so every real token fails signature validation; with no `Audience`,
`ValidateAudience = true` has nothing to match either. Under the AppHost without
`Authentication:*` set (`nShop.AppHost/AppHost.cs:38-48` forwards them only when present), Inventory is reachable
only with `Unauthenticated` results. Local development therefore needs an external identity provider, and the
repository provides none (`Apis/Inventory/nShop.Inventory.Api/README.md`).

**A4-4B authorization-authority startup gate (Observed + test-confirmed):** the API maps the actual host environment
through `AuthorizationEnvironmentMapper` (`Development→Development`, `IntegrationTest→IntegrationTest`,
`Production→Production`, `Staging→Other`; unknown/empty fails closed). `InventoryAuthorizationStartupValidator`
requires exactly one `IPermissionResolver`, a matching `AuthorizationAuthorityKind` per
`AuthorizationAuthorityPolicy`, and valid timeout/max-attempt options. `DevelopmentPermissionResolver` is registered
only in Development; `TestPermissionResolver` exists only in test infrastructure; no Trusted resolver is implemented.
Production and Staging/Other fail startup with no resolver, a Development resolver, or a Test resolver. Missing,
multiple, and invalid-option configurations also fail. Startup validation tests and the latest accepted full suite
(184/184 unit, 162/162 integration) passed on 2026-12-15; Production authorization is intentionally not operational.

**Other development-only weakenings (Observed):**

| Item | Evidence | Risk if copied to production |
| --- | --- | --- |
| PostgreSQL `admin`/`secret` committed as parameter values | `nShop.AppHost/appsettings.json` (`Parameters`) | Credential reuse |
| EventStoreDB runs with `EVENTSTORE_INSECURE=true`; clients use `tls=false` | `Aspire/nShop.Aspire.EventStoreDB/EventStoreDBResourceBuilderExtensions.cs:36`; `Aspire/nShop.Aspire.EventStoreDB/EventStoreDBResource.cs:21` | No TLS and no authentication on the event store |
| Kafka without SASL/TLS settings in any producer or consumer config | Topic 02 §2.3, Topic 03 §2.2 | Unauthenticated broker access (**Inference**: depends on the broker deployment) |
| Health endpoints only in Development | KL-26; `nShop.ServiceDefaults/Extensions.cs:112-128` | Not a weakening but a deliberate restriction. In Development `/health` and `/alive` are **anonymous**: they are mapped without `RequireAuthorization`, and there is no fallback policy. The template comment (`:114-115`) warns that exposing them outside Development has security implications. If they are enabled for production ([Topic 10 §10](./10-observability-and-operations.md#10-what-could-be-improved), item 10.5), restrict them to an internal port or host, or require authorization; today they report only `self`, so they leak little (KL-48) |

### 2.4 Catalog: why it is not tenant-safe

**Observed:**

1. No authentication, so any network caller may write.
2. `TenantId` is accepted from the request on create and stored in the first event
   (`Apis/Catalog/nShop.Catalog.Api/Handlers/Commands/CreateCategoryCommandHandler.cs:24-27`).
3. `UpdateCategoryCommand` implements `ITenancyEntity`, but its `TenantId` is never set or checked
   (`Apis/Catalog/nShop.Catalog.Api/Handlers/Commands/UpdateCategoryCommandHandler.cs:37-44`). The interface signals
   intent without enforcement.
4. Reads load by ID only: the event store (`Apis/Catalog/nShop.Catalog.Api/Handlers/Queries/FindCategoryByIdQueryHandler.cs:19`)
   and Mongo (`Apis/Catalog/nShop.Catalog.ReadModels.MongoDb/MongoDbReadModelSyncDataReader.cs:19-25`).
5. Full-text search has **no tenant filter and no published-status filter** (`// todo: use filters`,
   `Apis/Catalog/nShop.Catalog.Api/CatalogApi.FulltextSearch.cs:21-28`). Unpublished products of every tenant are
   searchable.
6. **References are not validated** (new **KL-44**). `Product.CategoryId` and `Category.ParentId` are stored without
   checking existence, tenant, or (for parents) cycles. The only category validator checks `Name`
   (`Apis/Catalog/nShop.Catalog.Api/Handlers/Commands/CreateCategoryCommandHandler.cs:60-66`). A product can belong to
   another tenant's category, or to a category that does not exist.

The stream ID is the aggregate GUID, not tenant-prefixed, and the `$all` relay is tenant-agnostic. Making Catalog
multitenant therefore requires authentication, a claim-based tenant context, tenant checks after every load
(`aggregate.TenantId == context.TenantId`, otherwise `NotFound`), tenant filters in Mongo and Elasticsearch queries,
and reference validation. **Unverified:** whether Catalog is intended to sit behind a trusted gateway (open question 3).

### 2.5 Authorization granularity

**Implemented in A4-4B (commit `aeb0c340`, Observed + Test-confirmed):** Inventory enforces operation-level
authorization for its nine gRPC operations. `AuthorizationBehavior` is the outermost MediatR behavior; it maps the
exact CLR `IRequest` type through `InventoryRequestAuthorizationMap` to one of nine permissions
(`inventory.balance.read`, `inventory.reservation.read`, `inventory.reservation.reserve`,
`inventory.reservation.release`, `inventory.reservation.fulfill`, `inventory.stock.receive`,
`inventory.stock.adjust`, `inventory.stock.return`, `inventory.stock.transfer`). Unmapped requests fail closed.

- Actor identity comes from authenticated `HttpContext.User` via `IInventoryActorContext`: exactly one canonical
  `actor_kind` (`user`, `service`, `system`) and exactly one non-empty mapped subject claim.
- User/Service require exactly one strict canonical non-zero `tenant_id` claim; missing, duplicate, malformed, zero, or whitespace-padded claims fail as `InvalidTenantContext`. System actors are denied before permission resolution.
- Grants are exact `ActorIdentity + TenantId + Permission` tuples. Empty valid grants produce `PermissionDenied`;
  missing/invalid/unverifiable authorization information, resolver failures, and timeouts fail closed as `AuthorizationUnavailable`.
- `RequireAuthorization()` still enforces authentication at the gRPC endpoint; Application authorization is
  authoritative for operation permission. No roles, wildcards, caller bypass flags, or technical-internal privileged
  requests exist.
- Development uses `DevelopmentPermissionResolver`; IntegrationTest uses test-only `TestPermissionResolver`;
  Production/Staging require `Trusted` authority and have no resolver, so they fail startup. No Trusted resolver,
  Production grant governance, or Production activation exists.

**Production blockers (unchanged by A4-4B):** approved Trusted authority (AD-07), V1 grant assignment (AD-11),
revocation/staleness (AD-14), and durable authorization audit (AD-15). Global System identity receives no tenant
permissions (AD-17). The previous authentication-only limitation **KL-45** is resolved for
Development/IntegrationTest operation enforcement; Production activation remains blocked by the four blockers above.

**Deferred capabilities and workflow limitations:** resource-level authorization (AD-12) and service-to-tenant
registry (AD-13) are deferred to A4-3B; `TenantSystemExecutionContext` (AD-10) is deferred and needed only when a
tenant-scoped system workflow is introduced. These are not universal Production blockers, but workflows requiring
resource ownership/assignment, service-to-tenant mapping, or tenant-scoped system execution cannot operate safely
without them. Current Inventory has no reservation ownership (`OrderId`, `UserId`, or `CustomerId`), no warehouse
assignment/ownership model, and no service-to-tenant mapping.

**No audit trail of the actor (Observed, AD-15 deferred).** `StockMovement` is a business movement ledger that
records tenant, warehouse, variant, type, quantity change, reference, and time, but no subject or client ID and no
authorization decision (`Apis/Inventory/nShop.Inventory.Domain/StockMovement.cs`). It is not an authorization decision
audit record. Inventory logs only failures, never the caller. So "which principal adjusted this stock?" still cannot
be answered durably; durable authorization audit remains a Production blocker.

### 2.6 Service-to-service identity: credential-neutral client

The former `InventoryBearerTokenInterceptor` was removed in commit `e878f28`. `RegisterInventoryClient`
(`Apis/Inventory/nShop.Inventory.Client/InventoryClientRegistrationExtensions.cs`) now registers a credential-neutral
typed gRPC client and does not forward ambient HTTP `Authorization` headers or reuse an end-user token. Callers that
require authentication must explicitly supply authorization metadata on each call; background/system callers must not
synthesize or reuse an end-user token. No production code calls `RegisterInventoryClient`; tests use it. No service
identity/token-exchange implementation exists yet.

### 2.7 Security abstractions and deferred system context

`nShop.Security.Abstractions` now backs Inventory operation authorization: `ActorIdentity` and
`TenantExecutionContext` are used by `IInventoryActorContext`/`AuthorizationBehavior`/`InventoryAuthorizer`;
`SystemExecutionContext` exists but is not a tenant-operation path. `TenantSystemExecutionContext` is deferred
(AD-10), and `SystemExecutionContext` does not inherit tenant permissions. `nShop.Tenancy.Abstractions`, `Core.Constants`,
and `Core.Api.Abstractions` remain mostly unused placeholders (KL-29 updated accordingly).

---

## 3. Problems the concepts solve

| Problem | Solved by |
| --- | --- |
| Tenant spoofing | Claim-only tenant resolution (Inventory) |
| Developer forgets a filter | EF global filters + write validation |
| Raw SQL bypasses ORM safety | Explicit predicates in raw SQL |
| Misconfigured deployment runs open | Startup checks outside Development; environment/authority validation fails closed |
| Unpermitted operation by a valid authenticated caller | Exact request→permission map + exact Actor+Tenant+Permission grant |
| Cross-tenant key collisions | Tenant-leading composite keys |

## 4. Repository implementation

See §2.2 (Inventory), §2.4 (Catalog), §2.5 (authorization), §2.6 (client).

## 5. Important source-code references

| Concern | Source |
| --- | --- |
| JWT options and startup checks | `Apis/Inventory/nShop.Inventory.Api/Program.cs` |
| Environment mapping and startup authority validation | `Apis/Inventory/nShop.Inventory.Api/Authorization/` |
| Actor and tenant context | `Apis/Inventory/nShop.Inventory.Api/Tenancy/HttpInventoryActorContext.cs`, `HttpInventoryTenantContext.cs` |
| Operation authorization behavior, grants, resolvers | `Apis/Inventory/nShop.Inventory.Application/Authorization/` |
| Filters and write validation | `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/InventoryDbContext.cs` |
| gRPC error mapping | `Apis/Inventory/nShop.Inventory.Api/InventoryGrpcService.cs` |
| Credential-neutral client | `Apis/Inventory/nShop.Inventory.Client/InventoryClientRegistrationExtensions.cs` |
| Catalog search | `Apis/Catalog/nShop.Catalog.Api/CatalogApi.FulltextSearch.cs` |
| Development transport settings | `Aspire/nShop.Aspire.EventStoreDB/EventStoreDBResourceBuilderExtensions.cs` |

## 6. Step-by-step flow: an Inventory call from another tenant

```mermaid
sequenceDiagram
  participant Cl as Client (tenant B token)
  participant MW as JwtBearer + Authorization
  participant H as GetStockBalance handler
  participant EF as InventoryDbContext
  Cl->>MW: GetStockBalance(warehouse, variant of tenant A)
  MW->>MW: validate token → principal with tenant_id = B
  MW->>H: authorized
  H->>H: HasValidTenant (B ≠ Empty)
  H->>EF: balances.GetAsync(B, w, v)
  EF->>EF: WHERE tenant_id = B AND … AND (filter) tenant_id = B
  EF-->>H: null
  H-->>Cl: NotFound (not PermissionDenied: existence is not leaked)
```

Returning `NotFound` rather than `PermissionDenied` for another tenant's resources avoids an existence oracle.
**Observed** in the test's assertion (`InventoryGrpcTests.cs:263-293`; `NotFound` at `:288`).

## 7. Design patterns and principles

Defense in depth; fail-safe defaults (`Guid.Empty`/missing permission → deny; authority unavailable → fail closed);
secure by configuration; ambient context (`IInventoryTenantContext`); shared database with discriminator columns (the
"pool" tenancy model); least privilege through exact permission grants (§2.5).

## 8. Architectural decisions and trade-offs

| Decision | Benefit | Cost |
| --- | --- | --- |
| Pool model (shared tables, `tenant_id` column) | One schema and one migration path; cheap tenants | Isolation is only as strong as the filters; noisy neighbors share locks and indexes |
| Ambient tenant context resolved per request | Handlers cannot forget to pass the tenant | Background work must construct a context explicitly (none exists today) |
| Redundant layers (predicate + filter + write check) | A single bug does not leak data | More code; an admin or cross-tenant task would need `IgnoreQueryFilters` (no call exists today) plus a tenant-free write path, since layer 4 rejects `Guid.Empty` |
| Permission-based operation authorization with exact Actor+Tenant+Permission grants | Least privilege for the nine operations without roles or wildcards | Requires a grant resolver; production governance and revocation are deferred blockers |
| Environment-bound authority policy | Development/Test cannot masquerade as Production | Production and Staging/Other cannot start until an approved Trusted resolver exists |
| Credential-neutral client; explicit per-call credentials | No ambient user-token forwarding to downstream services | Callers must supply credentials explicitly; no service identity/token exchange yet |
| Development skips auth checks | Easy startup | Local runs cannot authenticate without an external IdP; no Development grants are configured by default (Inference) |

Alternatives to the pool model: **schema per tenant** or **database per tenant** (stronger isolation, operational
cost) and **PostgreSQL Row-Level Security** (enforced by the database even for raw SQL, but it requires setting a
session variable per transaction, which interacts with connection pooling).

## 9. What the implementation does well

- Inventory never trusts client-supplied tenants, and it validates on both read and write. Its tested cross-tenant
  matrix includes `FOR UPDATE`, idempotency-key collisions, and operation-permission denial.
- The nine operations enforce exact permission grants through an outermost MediatR behavior; denied/unavailable
  requests do not reach handlers, start transactions, or create stock/movement/outbox side effects.
- Startup refuses insecure production JWT configuration and fails closed on environment/authority/resolver mismatch;
  Development/Test authorities cannot start Production or Staging/Other.
- Real JWT integration tests use a local signed OIDC issuer and the actual JwtBearer pipeline, including negative
  token cases and actor/tenant failures.
- Error responses do not leak internals, and cross-tenant access looks like `NotFound`.
- `Security.Abstractions` execution contexts are now wired into Inventory authorization, with tests.

## 10. What could be improved

| # | Issue | Option | Confidence |
| --- | --- | --- | --- |
| 10.1 | KL-03 Catalog has no auth or tenancy | Mirror Inventory's approach (§2.4 list) | High |
| 10.2 | KL-44 unvalidated references | Validate category existence and tenant on create/update; reject parent cycles | High |
| 10.3 | Production authorization has no Trusted resolver, grant governance, revocation, or durable audit (AD-07, AD-11, AD-14, AD-15) | Design and approve a governed authority/grant model before Production activation | High |
| 10.4 | Deferred capabilities: resource-level authorization and service-to-tenant registry (AD-12, AD-13) limit workflows requiring ownership/assignment or service-to-tenant mapping; TenantSystem (AD-10) is needed only for tenant-scoped system workflows | Define ownership/assignment/service mapping in A4-3B and system-tenant semantics in follow-ups; do not treat as universal Production blockers | High for affected workflows |
| 10.5 | Development host has no configured grants by default and no local IdP | Provide a documented development issuer/grant setup without weakening Production policy | Medium |
| 10.6 | Search ignores tenant and published status | Filter in the Elasticsearch query | High |

## 11. Failure scenarios and edge cases

| Scenario | Result | Status |
| --- | --- | --- |
| No token / invalid signed token to Inventory | `Unauthenticated` | Test-confirmed (fake-auth + RealJwt) |
| Missing/unknown/duplicate `actor_kind` or missing/invalid subject | `Unauthenticated` | Test-confirmed |
| Token without `tenant_id` or with invalid, duplicate, malformed, empty, or zero tenant claim | `PermissionDenied` | Test-confirmed |
| Valid actor without the operation permission | `PermissionDenied` | Test-confirmed |
| Resolver unavailable or timeout | `Unavailable` | Test-confirmed (unavailable resolver; unit timeout) |
| System actor on a tenant operation | `PermissionDenied`; resolver not called | Test-confirmed |
| Tenant B reads tenant A's balance with valid own-tenant permission | `NotFound` | Test-confirmed |
| Handler bug saves an entity of tenant A under context B | `InvalidOperationException` → `Internal` | Test-asserted (Docker) |
| Production/Staging without Trusted resolver; Development/Test resolver in Production | Startup fails | Test-confirmed |
| Production without `Authority`/`Audience` or insecure URL | Startup fails | Test-confirmed |
| Catalog caller updates another tenant's product | Succeeds | Observed |
| Catalog search | Returns all tenants' unpublished products | Observed |
| Product created in a nonexistent category | Accepted | Observed (KL-44) |
| Inventory client called without explicit authorization metadata | `Unauthenticated` | Test-confirmed / client has no ambient forwarding |
| A future `ExecuteUpdate` on a tenant-owned table | Filter still applies; `ValidateTrackedChanges` does not run | Inference from EF behavior; no such call today |

## 12. Alternative designs

| Alternative | Gain | Cost |
| --- | --- | --- |
| PostgreSQL RLS | Enforcement even for raw SQL and ad-hoc access | Per-transaction `SET`; pooling care; harder debugging |
| Tenant-prefixed stream IDs in EventStoreDB (`product-{tenant}-{id}`) | Tenant-scoped `$all` filtering and per-tenant replay | Stream-name changes are a persisted-contract migration (KL-05) |
| A gateway that enforces auth for Catalog | No code change in Catalog | Trusting the network; no defense in depth |
| Per-tenant Kafka topics | Isolation for consumers | Topic explosion; partition overhead |

## 13. Real-world engineering lessons

1. Tenant identity is a security property: derive it from authenticated claims only.
2. Make "no tenant" a single, denied state.
3. Layer enforcement so one forgotten predicate is not a breach.
4. Test the real authentication path at least once; test handlers that replace it prove only post-authentication behavior.
5. Return `NotFound` for cross-tenant access after operation authorization succeeds.
6. Keep production authority activation behind explicit environment/authority policy; fail closed until a Trusted implementation is approved.

## 14. Cross-topic connections

- Topic 06: advisory-lock keys include the tenant.
- Topic 07: idempotency keys are tenant-scoped.
- Topic 05: the outbox is cross-tenant; events carry the tenant.
- Topic 10: health-endpoint exposure (KL-26, KL-48); audit logging is covered here in §2.5, not in Topic 10.
- Topic 12: the prioritization of KL-03 and KL-44.

## 15. Practical exercises

| # | Exercise | Location |
| --- | --- | --- |
| 1 | For every Inventory query and raw SQL statement, state which layers (explicit predicate, global filter, write check) protect it, and name the raw SQL statements that have **no** global filter, explaining what confines each one. Use §2.2's raw-SQL table to check your answer. | `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/Repositories/` |
| 2 | Trace how `RealJwtInventoryGrpcTests` uses the local OIDC issuer and real JwtBearer to distinguish invalid JWT (`Unauthenticated`), missing tenant (`PermissionDenied`), missing permission (`PermissionDenied`), unavailable resolver (`Unavailable`), and cross-tenant `NotFound`. | `Tests/nShop.Inventory.IntegrationTests/RealJwtInventoryGrpcTests.cs`, `TestOidcIssuer.cs` |
| 3 | Design Catalog tenant enforcement: where does the check go after `FindAsync`? | `Apis/Catalog/nShop.Catalog.Api/Handlers/Commands/UpdateCategoryCommandHandler.cs` |
| 4 | Sketch PostgreSQL RLS policies for `stock_balances` and what changes in `InventoryDbContext` | `Persistence/Migrations` |
| 5 | Explain why a System actor is rejected before permission resolution and why `TenantSystemExecutionContext` is deferred (AD-10). | `AuthorizationBehavior.cs`; `nShop.Security.Abstractions` |

## 16. Self-assessment questions

<details><summary>1. Why does Inventory need both explicit predicates and global filters?</summary>They fail independently. The global filter does not cover <code>ExecuteSql</code> (the advisory locks) and adds nothing for the unfiltered outbox, so raw-SQL safety rests on the explicit tenant in the SQL text or lock key. Conversely, the filter protects a future LINQ query whose author forgets the predicate. Because the explicit <code>tenantId</code> and the filter both derive from the same claim, they cannot disagree in a correct request; they differ only in which programmer mistake they survive.</details>
<details><summary>2. Why can the outbox worker read all tenants' messages without violating layer 4?</summary>Its tenant context is <code>Guid.Empty</code> (no <code>HttpContext</code>), which would make every tenant-owned write throw. But <code>OutboxMessage</code> has no <code>TenantId</code>, no filter, and is not in <code>ValidateTrackedChanges</code>'s type list; its lease updates also use <code>ExecuteUpdate</code>, which bypasses the change tracker entirely. The price is that tenant isolation moves downstream: <code>inventory.events</code> is a shared topic, and consumers must filter by the payload's <code>TenantId</code>.</details>
<details><summary>3. What does `ITenancyEntity` on `UpdateCategoryCommand` guarantee?</summary>Nothing. The gRPC mapper never assigns <code>TenantId</code>, the handler never reads it, and the aggregate is loaded by ID alone. A marker interface without an enforcing component (a pipeline behavior or a post-load check) documents intent only; it can even mislead reviewers into assuming enforcement.</details>
<details><summary>4. Why might Inventory be unusable locally?</summary>In Development the JWT startup checks allow an empty <code>Authority</code> and <code>Audience</code>, and the Development permission resolver is registered with an empty grant set by default. Without an external identity provider or explicit development grants, real tokens or all operation calls fail closed. The repository provides no identity provider or development grant configuration.</details>
<details><summary>5. What do the fake-auth gRPC tests not prove?</summary>They do not prove real JWT signature, issuer, audience, or lifetime validation because a header-based handler replaces the default scheme. The separate <code>RealJwtInventoryGrpcTests</code> do exercise the actual JwtBearer pipeline with a local signed OIDC issuer and cover those negative cases as well as operation authorization, actor/tenant failures, resolver unavailability, and side-effect prevention.</details>
<details><summary>6. A teammate adds <code>ExecuteUpdateAsync</code> to bulk-release expired reservations from a background job. Which layers still protect tenants?</summary>The global filter would apply to the translated query, but with the job's <code>Guid.Empty</code> context it would match <b>no</b> rows (silently doing nothing), and <code>ValidateTrackedChanges</code> would not run at all. A correct design needs an explicit system/tenant system context (<code>SystemExecutionContext</code> today; <code>TenantSystemExecutionContext</code> deferred under AD-10), <code>IgnoreQueryFilters</code> with an explicit tenant predicate per tenant, and a review rule for set-based writes.</details>

## 17. Further reading

- OWASP: Multi-Tenant Security Cheat Sheet; Authorization Cheat Sheet
- Microsoft: EF Core global query filters; ASP.NET Core JWT bearer authentication
- RFC 8693, OAuth 2.0 Token Exchange
- PostgreSQL documentation: Row Security Policies
- AWS SaaS Lens: silo, pool, and bridge tenancy models
