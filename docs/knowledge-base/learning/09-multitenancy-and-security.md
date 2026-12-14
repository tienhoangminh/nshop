# Topic 09: Multitenancy and Security

> **Topic:** How tenant identity is established, propagated, and enforced, and where it is not · **Difficulty:** Intermediate · **Estimated study time:** 2–3 hours
> **Components:** Inventory API (JWT, tenant context, `InventoryDbContext`), Inventory client interceptor, Catalog API and read paths, AppHost and Aspire resources, `nShop.Security.Abstractions`, `nShop.Tenancy.Abstractions`
> **Last verified:** 2026-12-14 · **Status:** Verified (static). `nShop.Security.Abstractions.Tests` 28/28 run. Inventory tenant-isolation tests are Test-asserted (Docker, not run). Phase 4 reviewed (JWT checks re-verified against commit `2895c9f`).
> **Related:** [AI cross-cutting](../ai/cross-cutting.md#security-and-tenancy) (summary table) · [AI inventory](../ai/services/inventory.md#security-and-tenancy) · [Topic 06](./06-concurrency-control.md) (tenant-scoped locks) · [Topic 07](./07-idempotent-apis.md) (tenant-scoped idempotency keys) · [Learning index](./README.md)

---

## 1. Learning objectives

1. Explain the three questions of multitenant security: **who is calling** (authentication), **which tenant they act
   for** (tenant resolution), and **what data they may touch** (enforcement).
2. Trace Inventory's defense in depth from the JWT claim to the database row, and name which layer stops which class
   of bug.
3. Explain why Catalog, as written, cannot be multitenant-safe, and which design changes it would need.
4. Distinguish "secure by configuration" (fail-fast startup checks) from "secure by default", and find where the
   development configuration deliberately weakens security.
5. Evaluate unused security abstractions as design intent versus shipped behavior.

**Prerequisites:** basic OAuth2/JWT knowledge and EF Core query filters.

---

## 2. Fundamental concepts

### 2.1 Tenant identity must come from a trusted source

A tenant ID in a request body is **attacker-controlled**. A tenant ID in a validated token claim is **issuer-controlled**.
The two bounded contexts take opposite positions:

| Concern | Inventory | Catalog |
| --- | --- | --- |
| Authentication | JWT bearer: issuer, audience, signing key, lifetime, signed tokens, and expiry required (`Apis/Inventory/nShop.Inventory.Api/Program.cs:37-53`) | **None.** No authentication middleware and no `RequireAuthorization` (`Apis/Catalog/nShop.Catalog.Api/Program.cs:1-27`) |
| Authorization | `RequireAuthorization()` with the default policy, i.e. "authenticated" (`Apis/Inventory/nShop.Inventory.Api/Program.cs:67`) | None |
| Tenant source | `tenant_id` claim only (`Apis/Inventory/nShop.Inventory.Api/Tenancy/HttpInventoryTenantContext.cs:9-23`) | Request body, on create only (`Apis/Catalog/nShop.Catalog.Api/CatalogApi.Product.cs:18`, `Apis/Catalog/nShop.Catalog.Api/CatalogApi.Category.cs:10`) |
| Enforcement | Four layers (§2.2) | None on any read, update, publish, or search path (§2.4) |

**Observed.** The Inventory README states the contract explicitly: the tenant "is never accepted in a request"
(`Apis/Inventory/nShop.Inventory.Api/README.md:8-9`).

### 2.2 Inventory: defense in depth

```mermaid
flowchart LR
  T[JWT] -->|JwtBearer validates signature, iss, aud, exp| P[ClaimsPrincipal]
  P -->|HttpInventoryTenantContext: tenant_id claim or Guid.Empty| C[IInventoryTenantContext]
  C --> H[Layer 1: handler guard HasValidTenant → PermissionDenied]
  C --> R[Layer 2: explicit tenant predicates in every repository query, raw SQL included]
  C --> F[Layer 3: EF global query filters on 4 entities]
  C --> W[Layer 4: SaveChanges rejects writes whose TenantId differs from the context]
  K[Composite keys start with tenant_id] -.-> R
```

| Layer | Mechanism | Stops | Evidence |
| --- | --- | --- | --- |
| 0 | Missing or malformed claim → `Guid.Empty`; never throws | Ambiguity: "no tenant" has exactly one representation | `Apis/Inventory/nShop.Inventory.Api/Tenancy/HttpInventoryTenantContext.cs:13-21` |
| 1 | Every handler checks `HasValidTenant` first; failure maps to gRPC `PermissionDenied` | Authenticated principals without a tenant | `Apis/Inventory/nShop.Inventory.Application/Handlers/InventoryHandler.cs:9-11`; `Apis/Inventory/nShop.Inventory.Api/InventoryGrpcService.cs:183-187` |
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
- **Query filters also apply to `FromSqlInterpolated` (Inferred + Test-asserted).** EF documents that it treats a
  `FromSql` query as a subquery and composes LINQ over it; model-level filters are part of that composition, so the
  `FOR UPDATE` lookups are double-filtered. The EF query-filter page does not state the `FromSql` case explicitly, so
  this is Inferred from EF's composition model, and the cross-tenant `FOR UPDATE` test asserts the outcome (Docker, not
  run): `StockBalanceGetForUpdate_DoesNotExposeOrChangeAnotherTenantsRow`
  (`Tests/nShop.Inventory.IntegrationTests/InventoryPersistenceTests.cs:215`). Even if the filter were not composed,
  the explicit `tenant_id = {tenantId}` predicate (where `tenantId` is the handler's `TenantId`, i.e. the claim) would
  still confine the lock.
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
- **Error mapping hides internals.** Unknown exceptions become `Internal` with a generic message, and validation errors
  return only enum names (`Apis/Inventory/nShop.Inventory.Api/InventoryGrpcService.cs:166-171`).

**Tests:** `TenantIsolationAndAuthenticationAreEnforcedByGrpc` asserts `Unauthenticated` with no credentials,
`NotFound` for another tenant's data, and `PermissionDenied` for an empty tenant
(`Tests/nShop.Inventory.IntegrationTests/InventoryGrpcTests.cs:236`). Eight `InventoryPersistenceTests` cover
filtered reads and rejected cross-tenant writes (`:172`, `:339`, `:377`, `:421`, `:454`, …). All need Docker and were
not run. **Important caveat:** the gRPC tests replace JWT with a header-driven `InventoryTestAuthenticationHandler`
registered as the default scheme (`Tests/nShop.Inventory.IntegrationTests/InventoryGrpcTests.cs:485-489`). Real
token validation is never exercised. Only the *configured options* are asserted (`:384`). What the tests do still
prove (when run): `RequireAuthorization` rejects a request with no principal (`Unauthenticated`), and everything
**after** authentication — `HttpInventoryTenantContext` reading a `tenant_id` claim, the handler guard, the filters, and
the `NotFound` mapping — behaves as described. What they cannot prove: signature, issuer, audience, and lifetime
checks, or that a real identity provider's token carries `tenant_id` under exactly that claim name (JwtBearer's
inbound claim mapping leaves unknown claim types such as `tenant_id` unchanged; Inference).

### 2.3 Fail-fast configuration vs development defaults

**Observed:** outside Development, startup throws when `Authority` or `Audience` is missing
(`Apis/Inventory/nShop.Inventory.Api/Program.cs:18-26`). In **every** environment, a configured `Authority` that is not
an absolute HTTPS URL also throws (`Apis/Inventory/nShop.Inventory.Api/Program.cs:28-33`; this check is not gated on
the environment). `RequireHttpsMetadata` is not set, so JwtBearer keeps its default (`true`) and refuses to fetch
discovery metadata over HTTP. `ValidIssuer` is not set either: with an `Authority`, the issuer and signing keys come
from the authority's discovery document (Vendor Documented, ASP.NET Core JwtBearer). Four tests assert the startup
checks (Docker, not run): `InventoryGrpcTests.cs:310`, `:325`, `:340`, `:356`. This is **secure-by-configuration**:
a misdeployment cannot silently run without an issuer.

**In Development the presence checks are skipped** (`DevelopmentStartupAllowsMissingJwtConfiguration`, `:372`). That
test proves only that the host starts; it says nothing about whether requests can authenticate.

**Inference** (from Microsoft.IdentityModel behavior; not runtime-confirmed): with no `Authority` there is no
metadata endpoint and no signing key, so every real token fails signature validation; with no `Audience`,
`ValidateAudience = true` has nothing to match either. Under the AppHost without
`Authentication:*` set (`nShop.AppHost/AppHost.cs:38-48` forwards them only when present), Inventory is reachable
only with `Unauthenticated` results. Local development therefore needs an external identity provider, and the
repository provides none (`Apis/Inventory/nShop.Inventory.Api/README.md:26-28`).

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

**Observed:** Inventory's only policy is "authenticated". Any principal with a valid `tenant_id` may call every RPC,
including `AdjustStock` (arbitrary signed deltas) and `TransferStock`. There are no scopes, roles, or per-operation
policies (new **KL-45**). This may be acceptable when only trusted backend services hold tokens. It is risky when
end-user tokens reach the API, which the bearer-forwarding client (§2.6) makes plausible.

**No audit trail of the actor (Observed).** `StockMovement` records tenant, warehouse, variant, type, quantity change,
reference, and time, but no subject or client ID
(`Apis/Inventory/nShop.Inventory.Domain/StockMovement.cs:25-34`). Inventory logs only failures
(`Apis/Inventory/nShop.Inventory.Api/InventoryGrpcService.cs:168`), never the caller. So "which principal adjusted
this stock?" cannot be answered, which matters more once KL-45 lets every principal call `AdjustStock`.

### 2.6 Service-to-service identity: token forwarding

`InventoryBearerTokenInterceptor` copies the **incoming** HTTP request's `Authorization` header onto outgoing unary
calls, unless the caller set one (`Apis/Inventory/nShop.Inventory.Client/InventoryBearerTokenInterceptor.cs:10-40`).

- Every Inventory RPC is unary (`Apis/Inventory/nShop.Inventory.Api/Protos/inventory.proto:10-18`), so the
  interceptor covers the contract **for asynchronous calls**. It overrides only `AsyncUnaryCall`; the generated
  synchronous methods (for example `client.GetStockBalance(...)`) go through `BlockingUnaryCall`, which the base
  `Interceptor` passes through unchanged, so they would be sent **without** the forwarded token (Observed from the
  override set; no caller exists today).
- It forwards the incoming `Authorization` value verbatim, whatever its scheme.
- **Token passthrough** means the token's audience must include Inventory. Calls made from background work, which has
  no `HttpContext`, carry no token and fail with `Unauthenticated`. **Alternative:** OAuth 2.0 token exchange
  (RFC 8693) or client-credentials tokens for service identity.
- **Observed:** no production code calls `RegisterInventoryClient`. Its only caller is
  `Tests/nShop.Inventory.IntegrationTests/InventoryClientIntegrationTests.cs:18` (consistent with KL-27).

### 2.7 Unused abstractions (KL-29)

`nShop.Security.Abstractions` models `ActorIdentity` (user/service/system), `TenantExecutionContext` (which rejects an
empty tenant), and `SystemExecutionContext`, with immutability tests (**28/28 run**). This is a good design for
distinguishing "acting for a tenant" from "acting as the system", which is exactly the distinction the outbox worker
and a future Catalog relay need. **No service uses it.** Treat it as design intent, not shipped behavior.

---

## 3. Problems the concepts solve

| Problem | Solved by |
| --- | --- |
| Tenant spoofing | Claim-only tenant resolution (Inventory) |
| Developer forgets a filter | EF global filters + write validation |
| Raw SQL bypasses ORM safety | Explicit predicates in raw SQL |
| Misconfigured deployment runs open | Startup checks outside Development |
| Cross-tenant key collisions | Tenant-leading composite keys |

## 4. Repository implementation

See §2.2 (Inventory), §2.4 (Catalog), §2.6 (client).

## 5. Important source-code references

| Concern | Source |
| --- | --- |
| JWT options and startup checks | `Apis/Inventory/nShop.Inventory.Api/Program.cs:14-53` |
| Tenant context | `Apis/Inventory/nShop.Inventory.Api/Tenancy/HttpInventoryTenantContext.cs` |
| Filters and write validation | `Apis/Inventory/nShop.Inventory.Infrastructure/Persistence/InventoryDbContext.cs:29-36`, `:79-106` |
| gRPC error mapping | `Apis/Inventory/nShop.Inventory.Api/InventoryGrpcService.cs:183-200` |
| Token forwarding | `Apis/Inventory/nShop.Inventory.Client/InventoryBearerTokenInterceptor.cs` |
| Catalog search | `Apis/Catalog/nShop.Catalog.Api/CatalogApi.FulltextSearch.cs` |
| Development transport settings | `Aspire/nShop.Aspire.EventStoreDB/EventStoreDBResourceBuilderExtensions.cs:36` |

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
**Observed** in the test's assertion (`InventoryGrpcTests.cs:256-258`).

## 7. Design patterns and principles

Defense in depth; fail-safe defaults (`Guid.Empty` → deny); secure by configuration; ambient context
(`IInventoryTenantContext`); shared database with discriminator columns (the "pool" tenancy model); least privilege
(missing, §2.5).

## 8. Architectural decisions and trade-offs

| Decision | Benefit | Cost |
| --- | --- | --- |
| Pool model (shared tables, `tenant_id` column) | One schema and one migration path; cheap tenants | Isolation is only as strong as the filters; noisy neighbors share locks and indexes |
| Ambient tenant context resolved per request | Handlers cannot forget to pass the tenant | Background work must construct a context explicitly (none exists today) |
| Redundant layers (predicate + filter + write check) | A single bug does not leak data | More code; an admin or cross-tenant task would need `IgnoreQueryFilters` (no call exists today) plus a tenant-free write path, since layer 4 rejects `Guid.Empty` |
| Token passthrough between services | Simple; preserves the user's identity | Audience coupling; no service identity |
| Development skips auth checks | Easy startup | Local runs cannot authenticate without an external IdP (Inference) |

Alternatives to the pool model: **schema per tenant** or **database per tenant** (stronger isolation, operational
cost) and **PostgreSQL Row-Level Security** (enforced by the database even for raw SQL, but it requires setting a
session variable per transaction, which interacts with connection pooling).

## 9. What the implementation does well

- Inventory never trusts client-supplied tenants, and it validates on both read and write. Its tests cover the
  cross-tenant matrix, including `FOR UPDATE` and idempotency-key collisions across tenants
  (`Tests/nShop.Inventory.IntegrationTests/StockOperationTests.cs:167`).
- Startup refuses an insecure production configuration.
- Error responses do not leak internals, and cross-tenant access looks like `NotFound`.
- The unused `Security.Abstractions` design is sound and well tested.

## 10. What could be improved

| # | Issue | Option | Confidence |
| --- | --- | --- | --- |
| 10.1 | KL-03 Catalog has no auth or tenancy | Mirror Inventory's approach (§2.4 list) | High |
| 10.2 | KL-44 unvalidated references | Validate category existence and tenant on create/update; reject parent cycles | High |
| 10.3 | KL-45 no per-operation authorization | Scope- or role-based policies (for example `inventory:adjust`) | Medium (depends on the caller model) |
| 10.4 | Real JWT validation is untested | One test with a locally signed token and a configured key | High |
| 10.5 | Development cannot authenticate (Inference) | A development token issuer or a documented development scheme | Medium |
| 10.6 | Search ignores tenant and published status | Filter in the Elasticsearch query | High |

## 11. Failure scenarios and edge cases

| Scenario | Result | Status |
| --- | --- | --- |
| No token to Inventory | `Unauthenticated` | Test-asserted (Docker) |
| Token without `tenant_id` | `PermissionDenied` | Test-asserted (Docker) |
| Tenant B reads tenant A's balance | `NotFound` | Test-asserted (Docker) |
| Handler bug saves an entity of tenant A under context B | `InvalidOperationException` → `Internal` | Test-asserted (Docker) |
| Production without `Authority` | Startup fails | Test-asserted (Docker) |
| Catalog caller updates another tenant's product | Succeeds | Observed |
| Catalog search | Returns all tenants' unpublished products | Observed |
| Product created in a nonexistent category | Accepted | Observed (KL-44) |
| Inventory client called from a background job | `Unauthenticated` (no `HttpContext`) | Inference |
| Inventory client called with a generated **synchronous** method inside a request | Token not forwarded → `Unauthenticated` | Observed (interceptor overrides only `AsyncUnaryCall`); outcome Inference |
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
4. Test the real authentication path at least once; test handlers that replace it prove only authorization logic.
5. Return `NotFound` for cross-tenant access.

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
| 2 | Write a test that signs a JWT with a symmetric key and validates the real JwtBearer path. **Needs Docker** (the test class uses the PostgreSQL fixture). **Non-Docker alternative:** in a console app, build the same `TokenValidationParameters` as `Program.cs:42-52`, set `IssuerSigningKey` and `ValidIssuer`, and use `JsonWebTokenHandler.ValidateTokenAsync` to show which of a missing `tenant_id`, a wrong audience, and an expired token is rejected *by JWT validation* and which only by the handler guard | `Tests/nShop.Inventory.IntegrationTests/InventoryGrpcTests.cs`; `Apis/Inventory/nShop.Inventory.Api/Program.cs:37-53` |
| 3 | Design Catalog tenant enforcement: where does the check go after `FindAsync`? | `Apis/Catalog/nShop.Catalog.Api/Handlers/Commands/UpdateCategoryCommandHandler.cs:12-21` |
| 4 | Sketch PostgreSQL RLS policies for `stock_balances` and what changes in `InventoryDbContext` | `Persistence/Migrations` |
| 5 | Decide how the outbox worker should represent itself using `SystemExecutionContext` | `nShop.Security.Abstractions` |

## 16. Self-assessment questions

<details><summary>1. Why does Inventory need both explicit predicates and global filters?</summary>They fail independently. The global filter does not cover <code>ExecuteSql</code> (the advisory locks) and adds nothing for the unfiltered outbox, so raw-SQL safety rests on the explicit tenant in the SQL text or lock key. Conversely, the filter protects a future LINQ query whose author forgets the predicate. Because the explicit <code>tenantId</code> and the filter both derive from the same claim, they cannot disagree in a correct request; they differ only in which programmer mistake they survive.</details>
<details><summary>2. Why can the outbox worker read all tenants' messages without violating layer 4?</summary>Its tenant context is <code>Guid.Empty</code> (no <code>HttpContext</code>), which would make every tenant-owned write throw. But <code>OutboxMessage</code> has no <code>TenantId</code>, no filter, and is not in <code>ValidateTrackedChanges</code>'s type list; its lease updates also use <code>ExecuteUpdate</code>, which bypasses the change tracker entirely. The price is that tenant isolation moves downstream: <code>inventory.events</code> is a shared topic, and consumers must filter by the payload's <code>TenantId</code>.</details>
<details><summary>3. What does `ITenancyEntity` on `UpdateCategoryCommand` guarantee?</summary>Nothing. The gRPC mapper never assigns <code>TenantId</code>, the handler never reads it, and the aggregate is loaded by ID alone. A marker interface without an enforcing component (a pipeline behavior or a post-load check) documents intent only; it can even mislead reviewers into assuming enforcement.</details>
<details><summary>4. Why might Inventory be unusable locally?</summary>In Development the startup checks allow an empty <code>Authority</code> and <code>Audience</code>. JwtBearer then has no discovery document, hence no signing keys or issuer, and no audience to match, so every real token fails validation and every RPC returns <code>Unauthenticated</code> (Inference; no runtime test). The repository provides no identity provider or development token issuer.</details>
<details><summary>5. What do the gRPC auth tests not prove?</summary>That real JWT validation works: signature, issuer, audience, and lifetime checks never run, because a header-based handler replaces the default scheme. They do prove (when run with Docker) the post-authentication path: claim parsing, the tenant guard, filters, and the <code>NotFound</code> mapping. Only the configured validation options are asserted.</details>
<details><summary>6. A teammate adds <code>ExecuteUpdateAsync</code> to bulk-release expired reservations from a background job. Which layers still protect tenants?</summary>The global filter would apply to the translated query, but with the job's <code>Guid.Empty</code> context it would match <b>no</b> rows (silently doing nothing), and <code>ValidateTrackedChanges</code> would not run at all. A correct design needs an explicit system context (for example <code>SystemExecutionContext</code>, KL-29), <code>IgnoreQueryFilters</code> with an explicit tenant predicate per tenant, and a review rule for set-based writes.</details>

## 17. Further reading

- OWASP: Multi-Tenant Security Cheat Sheet; Authorization Cheat Sheet
- Microsoft: EF Core global query filters; ASP.NET Core JWT bearer authentication
- RFC 8693, OAuth 2.0 Token Exchange
- PostgreSQL documentation: Row Security Policies
- AWS SaaS Lens: silo, pool, and bridge tenancy models
