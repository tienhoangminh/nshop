using System.Text.Json;
using DotNet.Testcontainers.Containers;
using EventStore.Client;
using nShop.Catalog.Aggregates;
using nShop.Catalog.DomainEvents;
using nShop.Core;
using nShop.Infrastructure.EventStore.EventStoreDB;
using Testcontainers.KurrentDb;

namespace nShop.Catalog.IntegrationTests.EventStoreDB;

public class EventStoreDBTests
{
    [Fact]
    public async Task Should_Start_EventStoreDB_Container()
    {
        // Arrange
        var container = new KurrentDbBuilder(
            "kurrentplatform/kurrentdb:25.1"
        ).Build();

        try
        {
            // Act
            await container.StartAsync();

            // Assert
            Assert.True(container.State == TestcontainersStates.Running);
        }
        finally
        {
            await container.DisposeAsync();
        }
    }

    [Fact]
    public async Task Should_Append_And_Read_Event()
    {
        // Arrange
        await using var container = new KurrentDbBuilder(
            "kurrentplatform/kurrentdb:25.1"
        ).Build();

        await container.StartAsync();

        var host = container.Hostname;
        var port = container.GetMappedPublicPort(2113);

        var connectionString =
            $"esdb://{host}:{port}?tls=false";

        await using var client = new EventStoreClient(
            EventStoreClientSettings.Create(connectionString)
        );

        var streamName = $"test-stream-{Guid.NewGuid()}";

        var expectedPayload = new
        {
            ProductId = Guid.NewGuid(),
            Name = "Test Product"
        };

        var eventData = new EventData(
            Uuid.NewUuid(),
            "ProductCreated",
            JsonSerializer.SerializeToUtf8Bytes(expectedPayload)
        );

        // Act: Append
        await client.AppendToStreamAsync(
            streamName,
            StreamState.NoStream,
            new[] { eventData }
        );

        // Act: Read
        var readResult = client.ReadStreamAsync(
            Direction.Forwards,
            streamName,
            StreamPosition.Start
        );

        Assert.Equal(ReadState.Ok, await readResult.ReadState);

        var events = new List<ResolvedEvent>();

        await foreach (var resolvedEvent in readResult)
        {
            events.Add(resolvedEvent);
        }

        // Assert
        var actualEvent = Assert.Single(events);

        Assert.Equal(
            "ProductCreated",
            actualEvent.Event.EventType
        );

        var actualPayload = JsonSerializer.Deserialize<JsonElement>(
            actualEvent.Event.Data.Span
        );

        Assert.Equal(
            expectedPayload.ProductId.ToString(),
            actualPayload.GetProperty("ProductId").GetString()
        );

        Assert.Equal(
            expectedPayload.Name,
            actualPayload.GetProperty("Name").GetString()
        );
    }

    [Fact]
    public async Task Should_Add_And_Find_Product_Through_Repository()
    {
        // Arrange: Start a real KurrentDB container
        await using var container = new KurrentDbBuilder(
            "kurrentplatform/kurrentdb:25.1"
        ).Build();

        await container.StartAsync();

        var host = container.Hostname;
        var port = container.GetMappedPublicPort(2113);
        var connectionString = $"esdb://{host}:{port}?tls=false";

        await using var client = new EventStoreClient(
            EventStoreClientSettings.Create(connectionString)
        );

        var repository = new EventStoreDBRepository(client);

        var productId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var timestamp = DateTime.UtcNow;

        var product = Product.Create(
            id: productId,
            tenantId: tenantId,
            name: "Test Product",
            description: "Integration test product",
            categoryId: categoryId,
            price: 99.99,
            tags: ["test", "integration"],
            slug: "test-product",
            images: ["image-1.jpg"],
            groups: [],
            timeStamp: timestamp
        );

        // Act: Persist the aggregate
        var version = await repository.AddAsync(productId, product);

        // Simulate the application clearing pending events after persistence
        product.ResetEvents();

        // Load the aggregate from EventStoreDB
        var actual = await repository.FindAsync<Product>(productId);

        // Assert
        Assert.NotNull(actual);

        Assert.Equal(productId, actual.Id);
        Assert.Equal(tenantId, actual.TenantId);
        Assert.Equal("Test Product", actual.Name);
        Assert.Equal("Integration test product", actual.Description);
        Assert.Equal(categoryId, actual.CategoryId);
        Assert.Equal(99.99, actual.Price);

        Assert.Equal(["test", "integration"], actual.Tags);
        Assert.Equal(["image-1.jpg"], actual.Images);
        Assert.Empty(actual.Groups);

        Assert.Equal(timestamp, actual.CreatedAt);
        Assert.Equal(timestamp, actual.UpdatedAt);

        // One event was appended, so its revision should be 0
        Assert.Equal(0UL, version);
        Assert.Equal(0UL, actual.Version);

        // Replaying events must not create new pending events
        Assert.Empty(actual.PendingEvents);
    }

    [Fact]
    public async Task Should_Persist_And_Replay_Category_Data_And_Updates()
    {
        await using var container = new KurrentDbBuilder(
            "kurrentplatform/kurrentdb:25.1"
        ).Build();

        await container.StartAsync();

        var connectionString = $"esdb://{container.Hostname}:{container.GetMappedPublicPort(2113)}?tls=false";
        await using var client = new EventStoreClient(EventStoreClientSettings.Create(connectionString));
        var repository = new EventStoreDBRepository(client);

        var categoryId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var timestamp = DateTime.UtcNow;
        var category = Category.Create(categoryId, tenantId, parentId, "Books", "books", timestamp);
        var createdEvent = Assert.IsType<CategoryCreatedEvent>(Assert.Single(category.PendingEvents));

        Assert.Equal(tenantId, createdEvent.TenantId);
        Assert.Equal(parentId, createdEvent.ParentId);
        Assert.Equal("Books", createdEvent.Name);
        Assert.Equal("books", createdEvent.Slug);
        Assert.Equal(timestamp, createdEvent.Timestamp);

        await repository.AddAsync(categoryId, category);
        category.ResetEvents();

        var reloaded = await repository.FindAsync<Category>(categoryId);
        Assert.NotNull(reloaded);
        Assert.Equal(categoryId, reloaded.Id);
        Assert.Equal(tenantId, reloaded.TenantId);
        Assert.Equal(parentId, reloaded.ParentId);
        Assert.Equal("Books", reloaded.Name);
        Assert.Equal("books", reloaded.Slug);
        Assert.Equal(timestamp, reloaded.CreatedAt);
        Assert.Equal(timestamp, reloaded.UpdatedAt);

        reloaded.Update("Updated Books", "updated-books", null);
        await repository.UpdateAsync(categoryId, reloaded);

        var updated = await repository.FindAsync<Category>(categoryId);
        Assert.NotNull(updated);
        Assert.Equal(tenantId, updated.TenantId);
        Assert.Null(updated.ParentId);
        Assert.Equal("Updated Books", updated.Name);
        Assert.Equal("updated-books", updated.Slug);
        Assert.Equal(timestamp, updated.CreatedAt);
        Assert.True(updated.UpdatedAt >= timestamp);

        var rootCategoryId = Guid.NewGuid();
        var rootCategory = Category.Create(rootCategoryId, tenantId, null, "Root", "root", timestamp);
        await repository.AddAsync(rootCategoryId, rootCategory);
        var reloadedRoot = await repository.FindAsync<Category>(rootCategoryId);
        Assert.NotNull(reloadedRoot);
        Assert.Null(reloadedRoot.ParentId);
        Assert.Equal(tenantId, reloadedRoot.TenantId);
    }

    [Fact]
    public async Task Should_Return_Null_When_Product_Stream_Does_Not_Exist()
    {
        // Arrange: Start a real KurrentDB container
        await using var container = new KurrentDbBuilder(
            "kurrentplatform/kurrentdb:25.1"
        ).Build();

        await container.StartAsync();

        var host = container.Hostname;
        var port = container.GetMappedPublicPort(2113);
        var connectionString = $"esdb://{host}:{port}?tls=false";

        await using var client = new EventStoreClient(
            EventStoreClientSettings.Create(connectionString)
        );

        var repository = new EventStoreDBRepository(client);

        // Act: Persist the aggregate
        // Load the aggregate from EventStoreDB
        var actual = await repository.FindAsync<Product>(Guid.NewGuid());

        // Assert
        Assert.Null(actual);
    }

    [Fact]
    public async Task Should_Reject_Concurrent_Update_When_Expected_Revision_Is_Stale()
    {
        // Arrange: Start a real KurrentDB container
        await using var container = new KurrentDbBuilder(
            "kurrentplatform/kurrentdb:25.1"
        ).Build();

        await container.StartAsync();

        var host = container.Hostname;
        var port = container.GetMappedPublicPort(2113);
        var connectionString = $"esdb://{host}:{port}?tls=false";

        await using var client = new EventStoreClient(
            EventStoreClientSettings.Create(connectionString)
        );

        var repository = new EventStoreDBRepository(client);

        var productId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var timestamp = DateTime.UtcNow;

        var product = Product.Create(
            id: productId,
            tenantId: tenantId,
            name: "Test Product",
            description: "Integration test product",
            categoryId: categoryId,
            price: 99.99,
            tags: ["test", "integration"],
            slug: "test-product",
            images: ["image-1.jpg"],
            groups: [],
            timeStamp: timestamp
        );

        // Act: Persist the aggregate & Assert
        var version = await repository.AddAsync(productId, product);

        // Simulate the application clearing pending events after persistence
        product.ResetEvents();

        // Load the aggregate from EventStoreDB
        var actual1 = await repository.FindAsync<Product>(productId);
        var actual2 = await repository.FindAsync<Product>(productId);

        Assert.NotNull(actual1);
        Assert.NotNull(actual2);
        Assert.Equal(actual1.Version, actual2.Version);

        actual1.Update(
            name: "Test Product 1",
            description: actual1.Description,
            categoryId: actual1.CategoryId,
            tags: actual1.Tags,
            slug: actual1.Slug,
            images: actual1.Images,
            groups: actual1.Groups
        );

        actual2.Update(
            name: "Test Product 2",
            description: actual2.Description,
            categoryId: actual2.CategoryId,
            tags: actual2.Tags,
            slug: actual2.Slug,
            images: actual2.Images,
            groups: actual2.Groups
        );

        await repository.UpdateAsync<Product>(productId, actual1);
        await Assert.ThrowsAsync<WrongExpectedVersionException>(async () =>
            await repository.UpdateAsync<Product>(productId, actual2));

        var finalProduct = await repository.FindAsync<Product>(productId);

        Assert.NotNull(finalProduct);
        Assert.Equal("Test Product 1", finalProduct.Name);
        Assert.Equal(version + 1, finalProduct.Version);

        var streamResult = client.ReadStreamAsync(
            Direction.Forwards,
            DefaultStreamNameMapper.Instance.Map(productId),
            StreamPosition.Start
        );

        var eventCount = await streamResult.CountAsync();

        Assert.Equal(2, eventCount);
    }
}