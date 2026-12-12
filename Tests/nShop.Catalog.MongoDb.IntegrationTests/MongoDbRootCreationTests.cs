using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using nShop.Catalog.Client.Abstractions.Dtos;
using nShop.Catalog.DomainEvents;
using nShop.Catalog.SyncService.Abstractions;
using nShop.Catalog.SyncService.MongoDb;
using nShop.Core;

namespace nShop.Catalog.MongoDb.IntegrationTests;

[Collection(MongoDbRootCreationCollection.Name)]
public sealed class MongoDbRootCreationTests : IAsyncLifetime
{
    private readonly MongoDbRootCreationFixture fixture;

    public MongoDbRootCreationTests(MongoDbRootCreationFixture fixture)
    {
        this.fixture = fixture;
    }

    public async Task InitializeAsync()
    {
        await fixture.ResetDatabaseAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Product_create_is_inserted_at_revision_zero()
    {
        var productId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var handler = CreateHandler();

        await handler.HandleAsync(
            new ProductCreatedEvent
            {
                ProductId = productId,
                TenantId = Guid.NewGuid(),
                Name = "Keyboard",
                Timestamp = DateTime.UtcNow
            },
            new ProjectionEventMetadata(eventId, productId.ToString(), 0));

        var stored = await Products
            .Find(x => x.Id == productId)
            .FirstAsync();
        Assert.Equal(0, stored.ProjectionRevision);
        Assert.Equal(eventId, stored.LastEventId);
    }

    [Fact]
    public async Task Category_create_is_inserted_at_revision_zero()
    {
        var categoryId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var handler = CreateHandler();

        await handler.HandleAsync(
            new CategoryCreatedEvent
            {
                CategoryId = categoryId,
                TenantId = Guid.NewGuid(),
                Name = "Electronics",
                Slug = "electronics",
                Timestamp = DateTime.UtcNow
            },
            new ProjectionEventMetadata(eventId, categoryId.ToString(), 0));

        var stored = await Categories
            .Find(x => x.Id == categoryId)
            .FirstAsync();
        Assert.Equal(0, stored.ProjectionRevision);
        Assert.Equal(eventId, stored.LastEventId);
    }

    [Fact]
    public async Task Duplicate_id_with_matching_event_id_is_duplicate()
    {
        var productId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var handler = CreateHandler();
        var rootEvent = new ProductCreatedEvent
        {
            ProductId = productId,
            TenantId = Guid.NewGuid(),
            Name = "Keyboard",
            Timestamp = DateTime.UtcNow
        };
        var metadata = new ProjectionEventMetadata(eventId, productId.ToString(), 0);

        await handler.HandleAsync(rootEvent, metadata);
        await handler.HandleAsync(rootEvent, metadata);

        Assert.Equal(1, await Products.CountDocumentsAsync(x => x.Id == productId));
    }

    [Fact]
    public async Task Duplicate_id_with_conflicting_event_id_is_integrity_violation()
    {
        var productId = Guid.NewGuid();
        var handler = CreateHandler();
        var rootEvent = new ProductCreatedEvent
        {
            ProductId = productId,
            TenantId = Guid.NewGuid(),
            Name = "Keyboard",
            Timestamp = DateTime.UtcNow
        };

        await handler.HandleAsync(
            rootEvent,
            new ProjectionEventMetadata(Guid.NewGuid(), productId.ToString(), 0));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            handler.HandleAsync(
                rootEvent,
                new ProjectionEventMetadata(Guid.NewGuid(), productId.ToString(), 0)));
    }

    [Fact]
    public async Task Duplicate_key_from_another_unique_index_is_integrity_violation()
    {
        await Products.Indexes.CreateOneAsync(
            new CreateIndexModel<ProductDto>(
                Builders<ProductDto>.IndexKeys.Ascending(x => x.Name),
                new CreateIndexOptions<ProductDto> { Unique = true }));

        await Products.InsertOneAsync(new ProductDto
        {
            Id = Guid.NewGuid(),
            Name = "Unique name",
            ProjectionRevision = 0,
            LastEventId = Guid.NewGuid()
        });

        var productId = Guid.NewGuid();
        var handler = CreateHandler();

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            handler.HandleAsync(
                new ProductCreatedEvent
                {
                    ProductId = productId,
                    TenantId = Guid.NewGuid(),
                    Name = "Unique name",
                    Timestamp = DateTime.UtcNow
                },
                new ProjectionEventMetadata(Guid.NewGuid(), productId.ToString(), 0)));
    }

    [Fact]
    public async Task Concurrent_same_root_creation_converges()
    {
        var productId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var handler = CreateHandler();
        var rootEvent = new ProductCreatedEvent
        {
            ProductId = productId,
            TenantId = Guid.NewGuid(),
            Name = "Concurrent",
            Timestamp = DateTime.UtcNow
        };
        var metadata = new ProjectionEventMetadata(eventId, productId.ToString(), 0);

        await Task.WhenAll(
            handler.HandleAsync(rootEvent, metadata),
            handler.HandleAsync(rootEvent, metadata));

        Assert.Equal(1, await Products.CountDocumentsAsync(x => x.Id == productId));
    }

    [Fact]
    public async Task Existing_higher_revision_is_stale()
    {
        var productId = Guid.NewGuid();
        await Products.InsertOneAsync(new ProductDto
        {
            Id = productId,
            Name = "Higher",
            ProjectionRevision = 7,
            LastEventId = Guid.NewGuid()
        });

        await CreateHandler().HandleAsync(
            new ProductCreatedEvent
            {
                ProductId = productId,
                TenantId = Guid.NewGuid(),
                Name = "Higher",
                Timestamp = DateTime.UtcNow
            },
            new ProjectionEventMetadata(Guid.NewGuid(), productId.ToString(), 0));
    }

    [Fact]
    public async Task Existing_legacy_root_is_not_applied()
    {
        var productId = Guid.NewGuid();
        await Products.InsertOneAsync(new ProductDto
        {
            Id = productId,
            Name = "Legacy",
            ProjectionRevision = -1,
            LastEventId = null
        });

        await Assert.ThrowsAsync<ProjectionRootCreationLegacyException>(() =>
            CreateHandler().HandleAsync(
                new ProductCreatedEvent
                {
                    ProductId = productId,
                    TenantId = Guid.NewGuid(),
                    Name = "Legacy",
                    Timestamp = DateTime.UtcNow
                },
                new ProjectionEventMetadata(Guid.NewGuid(), productId.ToString(), 0)));
    }

    [Fact]
    public async Task Legacy_bson_without_projection_fields_deserializes_to_sentinel()
    {
        var productId = Guid.NewGuid();
        var raw = fixture.Database.GetCollection<BsonDocument>("ProductDto");
        await raw.InsertOneAsync(new BsonDocument
        {
            ["_id"] = new BsonBinaryData(productId, GuidRepresentation.Standard),
            ["Name"] = "Legacy"
        });

        var stored = await Products
            .Find(x => x.Id == productId)
            .FirstAsync();
        Assert.Equal(-1, stored.ProjectionRevision);
        Assert.Null(stored.LastEventId);
    }

    [Fact]
    public async Task Guid_and_revision_fields_round_trip()
    {
        var productId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        await Products.InsertOneAsync(new ProductDto
        {
            Id = productId,
            Name = "Round trip",
            ProjectionRevision = 0,
            LastEventId = eventId
        });

        var stored = await Products.Find(x => x.Id == productId).FirstAsync();
        Assert.Equal(productId, stored.Id);
        Assert.Equal(eventId, stored.LastEventId);
        Assert.Equal(0, stored.ProjectionRevision);
    }

    [Fact]
    public async Task Revision_zero_with_null_last_event_id_is_integrity_violation()
    {
        var productId = Guid.NewGuid();
        await Products.InsertOneAsync(new ProductDto
        {
            Id = productId,
            Name = "Missing identity",
            ProjectionRevision = 0,
            LastEventId = null
        });

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            CreateHandler().HandleAsync(
                new ProductCreatedEvent
                {
                    ProductId = productId,
                    TenantId = Guid.NewGuid(),
                    Name = "Missing identity",
                    Timestamp = DateTime.UtcNow
                },
                new ProjectionEventMetadata(Guid.NewGuid(), productId.ToString(), 0)));
    }

    private IMongoCollection<ProductDto> Products =>
        fixture.Database.GetCollection<ProductDto>("ProductDto");

    private IMongoCollection<CategoryDto> Categories =>
        fixture.Database.GetCollection<CategoryDto>("CategoryDto");

    private IReadModelSyncEventHandler CreateHandler()
    {
        return new MongoDbReadModelSyncFactory(
            fixture.Client,
            NullLoggerFactory.Instance,
            config => config.Database = MongoDbRootCreationFixture.DatabaseName)
            .GetSyncEventHandler();
    }
}
