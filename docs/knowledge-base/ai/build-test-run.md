# Build, Test, and Run

> Topic: How to build, test, and run locally · Last verified: 2026-12-15 (Batch 1 evidence clarification; session facts 2026-12-14) · Status: Partially verified. Historical 2026-12-14 Phase 3 session: every non-Docker suite was run (188 executions, all passing; see below). The full solution build and Docker suites were not run in that session. Later accepted A4 closure evidence (2026-12-15) is recorded separately; Batch 1 did not rerun builds or tests.
> Related: [configuration-map](./configuration-map.md), [repository-map](./repository-map.md)

## Facts

- Solution: `nShop.sln`, containing 33 projects; every project targets `net8.0`. There is no `global.json`, so the SDK
  version is not pinned (the local machine has 10.0.114).
- There is no CI, no Dockerfile, no `Directory.Build.props`, and no `Directory.Packages.props`.
- Test framework: xUnit 2.5.3. Testcontainers 4.17.0 is used for PostgreSQL `postgres:16-alpine` (Inventory),
  MongoDB `mongo:7.0` (Catalog.MongoDb), and KurrentDB `kurrentplatform/kurrentdb:25.1` (Catalog; the AppHost runs
  EventStoreDB 23.10). **Correction (Phase 3):** `Testcontainers.Kafka` and `Testcontainers.MongoDb` are referenced by
  `Catalog.IntegrationTests` but never used, so **no test runs against a real Kafka broker**. **Docker is required** for
  the integration projects.
- Test design, techniques, and gaps: [learning Topic 11](../learning/11-testing-with-real-infrastructure.md).

## Commands (standard .NET CLI)

```powershell
dotnet restore nShop.sln
dotnet build nShop.sln
# Unit and fake-based tests (no Docker)
dotnet test Tests/nShop.Inventory.UnitTests
dotnet test Tests/nShop.Catalog.SyncService.Tests
dotnet test Tests/nShop.Security.Abstractions.Tests
# Integration tests (Docker)
dotnet test Tests/nShop.Inventory.IntegrationTests
dotnet test Tests/nShop.Catalog.IntegrationTests
dotnet test Tests/nShop.Catalog.MongoDb.IntegrationTests
# Run the local stack (Docker)
dotnet run --project nShop.AppHost
```

## Local run caveats

| Caveat | Ref |
| --- | --- |
| SyncService is not started by the AppHost, so Catalog reads return nothing | KL-18 |
| The Inventory schema is not migrated automatically. Apply the EF migrations from `Apis/Inventory/nShop.Inventory.Infrastructure` (the design-time factory is `Persistence/InventoryDesignTimeDbContextFactory.cs`). | KL-31 |
| The relay start positions default to `Start` (replay all history) | [catalog-relay](./services/catalog-relay.md#configuration) |
| Inventory calls need a JWT with `tenant_id`, one canonical `actor_kind`, and one mapped subject claim plus an operation grant; Development registers a Development resolver with no grants by default, IntegrationTest is test-only, and Production/Staging require a Trusted resolver that is absent (startup blocked). No identity provider is included. | `Apis/Inventory/nShop.Inventory.Api/README.md`; [learning/09](../learning/09-multitenancy-and-security.md) |

## Known environment issue (2026-12-14)

`dotnet build nShop.sln` failed with **NU1100** (for example, `Confluent.Kafka`, `MediatR`, and `xunit` could not be
resolved) because the machine-level NuGet **PackageSourceMapping** excluded nuget.org. This is not a repository defect.
**Workaround (verified 2026-12-14):** restore with an isolated configuration that has only nuget.org as a source and no
source mapping. `--configfile` replaces the machine-level settings for that restore. The file
`docs/knowledge-base/tools/verification/topic-01-projection/nuget.config` is such a configuration:

```powershell
dotnet restore Tests/nShop.Catalog.SyncService.Tests/nShop.Catalog.SyncService.Tests.csproj --configfile docs/knowledge-base/tools/verification/topic-01-projection/nuget.config
dotnet test Tests/nShop.Catalog.SyncService.Tests/nShop.Catalog.SyncService.Tests.csproj --no-restore   # 56/56 passed
```

The same approach was verified for the other non-Docker suites (2026-12-14):

| Project | Result |
| --- | --- |
| `Tests/nShop.Catalog.SyncService.Tests` | 56/56 |
| `Tests/nShop.Inventory.UnitTests` | 58/58 |
| `Tests/nShop.Security.Abstractions.Tests` | 28/28 |
| `Tests/nShop.Catalog.IntegrationTests` with a filter excluding `EventStoreDBTests` and `PersistentSubscriptionRelayIntegrationTests` | 42/42, plus `CategoryDataIntegrityTests` 4/4 |

Docker was not available in the historical 2026-12-14 session, so the Testcontainers-based tests were not run there.
Later accepted A4 closure evidence (2026-12-15; commit `503bd05`): Inventory UnitTests 184/184 and IntegrationTests
162/162 including Docker/Testcontainers; historical A4-4B run 145/145. These A4 records were not rerun by Batch 1.
