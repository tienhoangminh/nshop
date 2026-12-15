# Catalog Write Side (gRPC → MediatR → Aggregates → EventStoreDB)

> Topic: Catalog commands and reads · Components: `nShop.Catalog.Api`, `nShop.Catalog.Abstractions`, `nShop.Infrastructure.EventStore.EventStoreDB`, `nShop.Core` · Last verified: 2026-12-14 (Batch 1 test-metadata clarification 2026-12-15) · Status: Verified for source/recorded non-Docker evidence; Batch 1 did not rerun tests
> Related: [catalog-relay](./catalog-relay.md) (what happens after an append), [catalog-projection](./catalog-projection.md) (where reads come from), [known-limitations](../known-limitations.md)

## Responsibility and boundaries

- **Owns:** the Catalog source of truth. This covers categories, products, variation dimensions, variants, prices, and publish state, stored as event streams in EventStoreDB.
- **Does not own:** read models. MongoDB, Elasticsearch, and Redis are written only by SyncService; this side only reads them.
  It also does not own stock, which belongs to Inventory.
- **The same process also hosts** the EventStoreDB→Kafka relay ([catalog-relay](./catalog-relay.md)).

## Entry points

| Entry | Location |
| --- | --- |
| Host bootstrap | `Apis/Catalog/nShop.Catalog.Api/Program.cs:4-27`. It calls `AddServiceDefaults`, `RegisterServices`, registers `IEventRepository`, `MapGrpcService<CatalogApi>`, then `RunAsync` and `PublishSystemStartedEventAsync`. |
| DI composition | `Apis/Catalog/nShop.Catalog.Api/Bootstrapping/RegisterServicesExtensions.cs:14-52`: gRPC, AutoMapper, MediatR (API and Abstractions assemblies), FluentValidation, the Kafka producer (`acks=all` + idempotence), `IEventBus`, `IProjectionBus` (unused, KL-10), the relays, MongoDB readers, and the Elasticsearch client. |
| gRPC contract | `Apis/Catalog/nShop.Catalog.Api/Protos/catalog.proto:7-30`. Service `catalog.CatalogService`; Kestrel is HTTP/2 only (`appsettings.json`). |
| gRPC implementation | `CatalogApi` partial classes: `CatalogApi.cs` (constructor and helpers), `.Category.cs`, `.Product.cs`, `.Variant.cs`, `.VariationDimension.cs`, `.FulltextSearch.cs` |

### RPC map

| RPC | Implementation | Handler / data source |
| --- | --- | --- |
| CreateCategory | `CatalogApi.Category.cs:7` | `Handlers/Commands/CreateCategoryCommandHandler.cs` → `Category.Create` → `AddAsync` |
| UpdateCategory | `CatalogApi.Category.cs:29` | `UpdateCategoryCommandHandler.cs` (no validator, no try/catch) |
| PublishCategory / UnpublishCategory | `CatalogApi.Category.cs:68` / `:87` | `PublishCategoryCommandHandler.cs` / `UnpublishCategoryCommandHandler.cs` |
| FindCategoryById | `CatalogApi.Category.cs:52` | MongoDB `IReadModelSyncDataReader<CategoryDto>` (not EventStoreDB) |
| CreateProduct | `CatalogApi.Product.cs:7` | `CreateProductCommandHandler.cs` |
| UpdateProduct | `CatalogApi.Product.cs:35` | `UpdateProductCommandHandler.cs` (the only handler that maps concurrency conflicts) |
| PublishProduct / UnpublishProduct | `CatalogApi.Product.cs:85` / `:101` | `PublishProductCommandHandler.cs` / `UnpublishProductCommandHandler.cs` |
| FindProductById | `CatalogApi.Product.cs:61` | MongoDB `IReadModelSyncDataReader<ProductDto>` |
| AddVariationDimensions | `CatalogApi.VariationDimension.cs:8` | `AddVariationDimensionCommandHandler.cs` |
| AddVariant / UpdateVariant / UpdateVariantPrice | `CatalogApi.Variant.cs:7` / `:37` / `:60` | `AddVariantCommandHandler.cs` / `UpdateVariantCommandHandler.cs` / `UpdateVariantPriceCommandHandler.cs` |
| FulltextSearch | `CatalogApi.FulltextSearch.cs:9` | Elasticsearch index `productindexdocument` (KL-08) |
| FindCategories, FindProducts, UpdateProductGroups | — | **Unimplemented** (KL-01) |

## Important types

| Type | Location | Notes |
| --- | --- | --- |
| `Product` aggregate | `Apis/Catalog/nShop.Catalog.Abstractions/Aggregates/Product.cs` | `Create` (`:30`), `Update` (`:73`), `Publish` / `Unpublish`, `AddVariant`, `AddVariationDimension`, `UpdateVariant`, `UpdateVariantPrice`. `Project(object)` is the replay switch (`:192-246`); invariants are enforced inside the private `Apply` methods. |
| `Category` aggregate | `.../Aggregates/Category.cs` | `Create`, `Update`, `Publish`, `Unpublish`, `Project`. It normalizes `Guid.Empty` parents to `null` (`NormalizeLegacyParentId`). |
| Domain events | `.../DomainEvents/*.cs` (namespace `nShop.Catalog.DomainEvents`) | `ICatalogEvent : IDomainEvent, INotification`. The hierarchy is `ProductEvent` → {Created → **Updated**, Published, Unpublished, Deleted, VariationDimension*, `VariantEvent` → Variant*} and `CategoryEvent` → {Created, Updated, Published, Unpublished}. **`ProductUpdatedEvent : ProductCreatedEvent`** (KL-06). |
| `IEventRepository` | `nShop.Core/SeedWork/IEventRepository.cs` | Methods: `FindAsync`, `AddAsync`, `UpdateAsync`, `DeleteAsync` (`DeleteAsync` = `UpdateAsync`) |
| `EventStoreDBRepository` | `Infrastructure/EventStore/nShop.Infrastructure.EventStore.EventStoreDB/EventStoreDBRepository.cs` | Stream = `Guid.ToString()` (`nShop.Core/DefaultStreamNameMapper.cs`). Event type = CLR FullName (`DefaultEventTypeNameMapper.cs`). Payload = System.Text.Json. |
| `Result` / `Result<T>` / `ResultError` / `ValidationError` | `nShop.Core/SeedWork/Results/` | `ResultStatus` is `Success`, `NotFound`, `Invalid`, or `Failure`. `ValidationError.ErrorCode == "Validation"`. |
| gRPC error mapping | `CatalogApi.cs:67-80` (`CreateRpcException`) | `NotFound` → NotFound; `Invalid` or any `"Validation"` error → InvalidArgument; everything else → Internal. `ParseGuid` throws InvalidArgument. |

## Execution flow: create (example `CreateProduct`)

```mermaid
sequenceDiagram
  participant C as gRPC client
  participant A as CatalogApi
  participant M as MediatR
  participant H as CreateProductCommandHandler
  participant P as Product
  participant R as EventStoreDBRepository
  participant E as EventStoreDB
  C->>A: CreateProduct(request)
  A->>A: ParseGuid(category, groups, tenant) (InvalidArgument on bad input)
  A->>M: Send(CreateProductCommand)
  M->>H: Handle
  H->>H: id = GuidHelpers.NewGuidVersion7()
  H->>P: Product.Create(...) (Apply + record ProductCreatedEvent)
  H->>R: AddAsync(id, product)
  R->>E: AppendToStream(id, StreamState.NoStream, events)
  E-->>R: NextExpectedStreamRevision
  H-->>A: Result.Success(ProductId)
  A-->>C: GrpcCreateProductResponse
```

Evidence: `CatalogApi.Product.cs:7-33` → `CreateProductCommandHandler.cs:14-23` → `EventStoreDBRepository.cs:72-88`.
`CreateProduct` has no validator. `CreateCategory` validates only `Name` (`CreateCategoryCommandHandler.cs:60-66`).

## Execution flow: update (load, mutate, append)

1. The handler calls `FindAsync<T>(id)` (`Infrastructure/EventStore/nShop.Infrastructure.EventStore.EventStoreDB/EventStoreDBRepository.cs:19-70`). This reads the stream forward, calls `Project` for each
   event, and sets `Version = EventNumber`. It returns `null` on `StreamNotFound`; most handlers turn that into
   `Result.NotFound()`, but the variant handlers turn it into `ValidationError` (KL-02).
2. The handler calls an aggregate method. `Apply` enforces the invariants and may throw `InvalidOperationException` or `ArgumentException`.
3. The handler calls `UpdateAsync(id, aggregate)` → `AppendToStreamAsync(stream, expectedRevision: aggregate.Version, ...)` (`:90-111`).
   This is **optimistic concurrency**: a stale version throws `WrongExpectedVersionException`.
4. Finally, `ResetEvents()` is called and `Result.Success` is returned.

Because publishes happen later, through the relay, the transaction boundary is the **single stream append**. The handler
never publishes to Kafka directly.

## Data in and out

- **Input:** protobuf requests. IDs arrive as strings, and prices as `double`.
- **Output:** events appended to stream `<aggregate-guid>`. The event type is `nShop.Catalog.DomainEvents.<Name>` and the
  payload is JSON (default `JsonSerializer` options).
- **Reads:** MongoDB collections `ProductDto` and `CategoryDto` in database `Catalog`
  (`CatalogMongoReadModelRegistrationExtensions.cs`), and the Elasticsearch index `productindexdocument`.
  See [data-stores](../data-stores.md).

## Failure handling summary

| Failure | Behavior | Ref |
| --- | --- | --- |
| Malformed GUID or display style | `RpcException(InvalidArgument)` before MediatR is called | `CatalogApi.cs:31-63`, `CatalogApi.VariationDimension.cs:22-25` |
| Aggregate rule violation | Variant, dimension, and `UpdateProduct` handlers catch it and return `Failure` (→ Internal, message leaked). Publish, unpublish, and category handlers let it escape. | KL-02 |
| Concurrent update | Only `UpdateProduct` maps it (to `ConcurrencyConflict` → Internal). Other handlers return a generic failure or let it escape. | KL-02 |
| EventStoreDB unavailable | Exceptions propagate as above; there is no retry policy | — |
| Read-model miss | `NotFound` (this can also mean "not projected yet" or "SyncService not running", KL-18) | `CatalogApi.Product.cs:65-68` |

## Configuration

| Key | Use | Source |
| --- | --- | --- |
| `ConnectionStrings:eventstore` | Repository and relay client | `Apis/Catalog/nShop.Catalog.Api/Program.cs:11`, `Apis/Catalog/nShop.Catalog.Api/Publishing/CatalogEventRelayExtensions.cs:30` |
| `ConnectionStrings:event-bus` | Aspire Kafka producer | `RegisterServicesExtensions.cs:35` |
| `ConnectionStrings:catalog-mongo-db` | MongoDB readers | `RegisterServicesExtensions.cs:47` |
| `ConnectionStrings:elasticsearch` | Full-text search | `RegisterServicesExtensions.cs:48-51` |
| `Catalog:EventRelay:*` | Relay ([catalog-relay](./catalog-relay.md#configuration)) | `EventRelayOptions.cs` |

For all keys, see [configuration-map](../configuration-map.md).

## Tests

| Test file | Covers | Needs Docker |
| --- | --- | --- |
| `Tests/nShop.Catalog.IntegrationTests/Grpc/CatalogApiMappingTests.cs` | RPC → command mapping, status mapping, unimplemented RPCs | no |
| `Tests/nShop.Catalog.IntegrationTests/EventStoreDB/EventStoreDBTests.cs` | Append/read, replay, stale expected revision | yes (KurrentDB) |
| `Tests/nShop.Catalog.IntegrationTests/CategoryDataIntegrityTests.cs` | Category tenant/parent/slug round-trip, legacy empty parent | no (fakes/AutoMapper only) |
| `Tests/nShop.Catalog.IntegrationTests/DependencyInjection/CatalogDependencyRegistrationTests.cs` | Every handler and validator resolves | no |

**Gaps:** no tests cover aggregate invariants directly, handler error paths for publish/unpublish, or concurrency on
handlers other than `UpdateProduct`.

## Known limitations

KL-01, KL-02, KL-03, KL-04, KL-05, KL-06, KL-07, KL-08, KL-09, KL-10, KL-41 (unknown event types skipped on load), KL-42 (`FindAsync` version = start position), KL-43 (writes are not retry-safe; see [Topic 07](../../learning/07-idempotent-apis.md)).

Deep dives: [Topic 04: event sourcing and CQRS](../../learning/04-event-sourcing-and-cqrs.md) and [Topic 06: concurrency control](../../learning/06-concurrency-control.md). `CategoryDataIntegrityTests` (4/4) and `CatalogApiMappingTests` were run on 2026-12-14. Details are in [known-limitations](../known-limitations.md).
