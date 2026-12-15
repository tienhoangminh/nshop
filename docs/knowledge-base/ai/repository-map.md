# Repository Map

> Topic: Where everything lives · Last verified: 2026-12-14 · Status: Verified
> Related: [architecture](./architecture.md), [README](./README.md)

## Folder layout

| Path | Contents | Deployable? |
| --- | --- | --- |
| `nShop.AppHost/` | Aspire orchestrator (`AppHost.cs`) | dev only |
| `nShop.ServiceDefaults/` | OpenTelemetry, health, resilience, and discovery defaults for **web** apps | lib |
| `nShop.AppDefaults/` | The same for **worker** apps (SyncService) | lib |
| `nShop.Core/` | Seedwork (`SeedWork/`), `IntegrationEvent/`, stream and type name mappers, `ProjectionRevisionClassifier`, `ProjectionEventMetadata` | lib |
| `nShop.Shared/` | `ServiceConnectionNames`, `GuidHelpers` | lib |
| `nShop.Security.Abstractions/` | Execution-context records (`ActorIdentity`, tenant/system contexts); wired into Inventory operation authorization | lib |
| `nShop.Core.Constants/`, `nShop.Core.Api.Abstractions/` | Placeholders (`Class1` only) | lib |
| `Tenancy/nShop.Tenancy.Abstractions/` | Tenant model, resolvers, host matchers (mostly unused) | lib |
| `Aspire/nShop.Aspire.EventStoreDB/` | Custom Aspire resource for EventStoreDB `23.10.1-jammy` | dev lib |
| `Infrastructure/EventStore/nShop.Infrastructure.EventStore.EventStoreDB/` | `EventStoreDBRepository` | lib |
| `Infrastructure/nShop.Infrastructure.EventBus.Kafka/` | `KafkaEventBus : IEventBus` | lib |
| `Infrastructure/nShop.Infrastructure.KafkaPullService/` | Generic Kafka consumer worker with retry and DLQ | lib |
| `Apis/Catalog/nShop.Catalog.Api/` | **Catalog gRPC API + relay host** | **yes** |
| `Apis/Catalog/nShop.Catalog.SyncService/` | **Projection worker** | **yes** (not in the AppHost) |
| `Apis/Catalog/nShop.Catalog.Abstractions/` | Aggregates, domain and integration events, the Elasticsearch doc type, `IProjectionBus` | lib |
| `Apis/Catalog/nShop.Catalog.SyncService.{Abstractions,MongoDb}/`, `nShop.Catalog.ReadModels.MongoDb/` | Read-model interfaces, MongoDB writer, MongoDB reader | lib |
| `Apis/Catalog/nShop.Catalog.Client{,.Abstractions}/` | gRPC client registration; DTOs | lib |
| `Apis/Catalog/nShop.Catalog.ProjectionBus.Kafka/` | Unused projection bus (KL-10) | lib |
| `Apis/Inventory/nShop.Inventory.Api/` | **Inventory gRPC API + outbox worker** | **yes** |
| `Apis/Inventory/nShop.Inventory.{Application,Domain,Infrastructure,Client}/` | Clean-architecture layers and typed client | lib |
| `Tests/` | 6 test projects (see each service document's Tests section) | — |

## Entry points (`Program.cs`)

| Process | File | Host type |
| --- | --- | --- |
| AppHost | `nShop.AppHost/AppHost.cs` | `DistributedApplication` |
| Catalog API | `Apis/Catalog/nShop.Catalog.Api/Program.cs` | `WebApplication` (gRPC, HTTP/2) |
| Catalog SyncService | `Apis/Catalog/nShop.Catalog.SyncService/Program.cs` | `Host.CreateApplicationBuilder` (worker) |
| Inventory API | `Apis/Inventory/nShop.Inventory.Api/Program.cs` | `WebApplication` (gRPC) |

## Project reference graph

Production projects only; test references are listed in the service documents.

```mermaid
flowchart TD
  AppHost --> CatApi & InvApi & AspireESDB
  CatApi[Catalog.Api] --> ESDBRepo[Infra.EventStore.EventStoreDB] & EvBus[Infra.EventBus.Kafka] & SvcDef[ServiceDefaults] & CatAbs[Catalog.Abstractions] & ProjBus[Catalog.ProjectionBus.Kafka] & ReadMongo[Catalog.ReadModels.MongoDb] & SyncAbs[Catalog.SyncService.Abstractions]
  CatSync[Catalog.SyncService] --> Pull[Infra.KafkaPullService] & AppDef[AppDefaults] & CatAbs & ClientAbs[Catalog.Client.Abstractions] & SyncAbs & SyncMongo[Catalog.SyncService.MongoDb]
  SyncMongo --> SyncAbs & ReadMongo
  ReadMongo --> ClientAbs & SyncAbs
  SyncAbs --> CatAbs & ClientAbs & Core
  ClientAbs --> CatAbs
  CatClient[Catalog.Client] --> CatApi
  ProjBus --> CatAbs
  CatAbs --> Core & Tenancy[Tenancy.Abstractions]
  InvApi[Inventory.Api] --> InvApp[Inventory.Application] & InvInfra[Inventory.Infrastructure] & SvcDef
  InvInfra --> EvBus & InvApp & InvDom[Inventory.Domain]
  InvApp --> Core & InvDom & Security[Security.Abstractions]
  InvClient[Inventory.Client] --> InvApi
  ESDBRepo & EvBus & Pull --> Core
  Core --> Shared
```

Catalog and Inventory have **no** project references to each other.

## Technology stack

| Area | Package (version) | Where |
| --- | --- | --- |
| Runtime | .NET 8 | all |
| Aspire hosting | `Aspire.AppHost.Sdk` 13.3.0; `Aspire.Hosting.*` 13.3.0 | AppHost, Aspire.EventStoreDB |
| Aspire clients | `Aspire.Confluent.Kafka` **8.2.2**; `Aspire.Elastic.Clients.Elasticsearch` 13.3.0; `Aspire.MongoDB.Driver` 13.4.0; `Aspire.StackExchange.Redis.DistributedCaching` 13.4.6 | Catalog API, SyncService |
| gRPC | `Grpc.AspNetCore` **2.57.0** (Catalog) / **2.80.0** (Inventory); `Grpc.Net.ClientFactory` 2.80.0; `Grpc.Tools` 2.82.0; `Google.Protobuf` 3.35.1 | APIs, clients |
| Messaging | `Confluent.Kafka` 2.15.0; `EventStore.Client.Grpc.Streams` / `.PersistentSubscriptions` 23.3.9 | Infrastructure |
| In-process | `MediatR` **12.4.1** (Core, Catalog.Abstractions, Inventory.Application) / **14.1.0** (KafkaPullService); `AutoMapper` 13.0.1; `FluentValidation.DependencyInjectionExtensions` 11.10.0 | — |
| Search | `Elastic.Clients.Elasticsearch` 8.19.4 | Catalog API |
| Relational | `Npgsql.EntityFrameworkCore.PostgreSQL` 8.0.11; `Microsoft.EntityFrameworkCore.Design` 8.0.11 | Inventory.Infrastructure |
| Auth | `Microsoft.AspNetCore.Authentication.JwtBearer` 8.0.11 | Inventory API |
| Telemetry | OpenTelemetry 1.15.x (ServiceDefaults) / 1.16.0 (AppDefaults) | — |

Version drift is tracked as KL-28. Test package versions are in the `Tests/*/*.csproj` files.
