# Configuration Map

> Topic: Every configuration key read by production code · Last verified: 2026-12-14 · Status: Verified
> Related: [build-test-run](./build-test-run.md), [architecture](./architecture.md#runtime-topology-aspire)

The **Req** column means: **Y** = startup fails if the key is missing; **N** = a default exists; **Dev** = required only
outside Development.

## Connection strings (Aspire `WithReference` injects `ConnectionStrings__<name>`)

| Name | Consumer | Req | Read at |
| --- | --- | --- | --- |
| `eventstore` | Catalog API (repository and relay) | Y | `Apis/Catalog/nShop.Catalog.Api/Program.cs:11`; `Apis/Catalog/nShop.Catalog.Api/Publishing/CatalogEventRelayExtensions.cs:30-31` |
| `event-bus` | Catalog API, SyncService, Inventory API | Y | `Apis/Catalog/nShop.Catalog.Api/Bootstrapping/RegisterServicesExtensions.cs:35`; `Apis/Catalog/nShop.Catalog.SyncService/Program.cs:8`; `Apis/Inventory/nShop.Inventory.Infrastructure/DependencyInjection.cs:36-40` |
| `catalog-mongo-db` | Catalog API (readers), SyncService (writer) | Y | `RegisterServicesExtensions.cs:47`; `Apis/Catalog/nShop.Catalog.SyncService/RegistrationExtensions.cs:11` |
| `elasticsearch` | Catalog API, SyncService | Y | `RegisterServicesExtensions.cs:48`; `Apis/Catalog/nShop.Catalog.SyncService/RegistrationExtensions.cs:27-45` |
| `redis` | SyncService | Y | `Apis/Catalog/nShop.Catalog.SyncService/Program.cs:32`. **The AppHost provides `cache`** (KL-18). |
| `inventory-db` | Inventory API | Y | `Apis/Inventory/nShop.Inventory.Infrastructure/DependencyInjection.cs:19-23` |
| `cache`, `catalog-db` | Catalog API (injected by the AppHost) | — | **Unused** (KL-10) |

Constant names are defined in `nShop.Shared/ServiceConnectionNames.cs`. Inventory uses string literals instead.

## Application keys

| Key | Default | Req | Consumer / ref |
| --- | --- | --- | --- |
| `Catalog:EventRelay:IntegrationStartFrom`, `ProjectionStartFrom` | — | Y | Relay (`Apis/Catalog/nShop.Catalog.Api/Publishing/CatalogEventRelayExtensions.cs:13-26`). The AppHost passes its own config value, or `Start` if none (`nShop.AppHost/AppHost.cs:30-33`). |
| `Catalog:EventRelay:{Integration,Projection}{GroupName,Topic}`, `MaxRetryCount`, `MessageTimeoutSeconds`, `BufferSize`, `CheckPointAfterSeconds`, `CheckPointLowerBound`, `CheckPointUpperBound`, `ReconnectDelaySeconds` | see [catalog-relay](./services/catalog-relay.md#configuration) | N | `Publishing/EventRelayOptions.cs` |
| `Kafka:GroupId`, `Kafka:Topic`, `Kafka:DlqTopic` | from `appsettings.json` | Y | `Apis/Catalog/nShop.Catalog.SyncService/Program.cs:9-11` |
| `Kafka:Retry:MaxProcessingAttempts`, `InitialBackoffMilliseconds`, `MaxBackoffMilliseconds` | 3 / 250 / 5000 | N | `Apis/Catalog/nShop.Catalog.SyncService/Program.cs:12-14` |
| `SyncHandlerType` | `MongoDb` (appsettings) | Y | `Apis/Catalog/nShop.Catalog.SyncService/RegistrationExtensions.cs:9` |
| `IsExternalServiceMode` | unset → external branch | N | `Apis/Catalog/nShop.Catalog.SyncService/RegistrationExtensions.cs:27` |
| `Inventory:Kafka:Topic` | `inventory.events` | N | `Apis/Inventory/nShop.Inventory.Infrastructure/DependencyInjection.cs:42` |
| `Authentication:Authority` (HTTPS), `Authentication:Audience` | — | Dev | `Apis/Inventory/nShop.Inventory.Api/Program.cs:14-33`; forwarded by `AppHost.cs:38-48` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | unset → no exporter | N | `nShop.ServiceDefaults/Extensions.cs:82-100`; `nShop.AppDefaults/AppDefaultsExtensions.cs:62-78` |
| `TenantId` | — | (unused) | `Tenancy/nShop.Tenancy.Abstractions/TenancyExtensions.cs:8-13` has no production caller (KL-29) |

## AppHost parameters and secrets

- `pg-username` / `pg-password` are Aspire secret parameters. **Development values (`admin`/`secret`) are committed** in
  `nShop.AppHost/appsettings.json`. These are local-development credentials only.
- `UserSecretsId` is set in `nShop.AppHost/nShop.AppHost.csproj`.
- The custom EventStoreDB resource runs with `EVENTSTORE_INSECURE=true`
  (`Aspire/nShop.Aspire.EventStoreDB/EventStoreDBResourceBuilderExtensions.cs:32-43`).
