using System.Text.Json;
using AutoMapper;
using nShop.Catalog.Aggregates;
using nShop.Catalog.Api.Handlers.Commands;
using nShop.Catalog.Client.Abstractions.Dtos;
using nShop.Catalog.DomainEvents;
using nShop.Catalog.SyncService.MongoDb;
using nShop.Core.SeedWork;

namespace nShop.Catalog.IntegrationTests;

public class CategoryDataIntegrityTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Create_handler_preserves_tenant_parent_name_and_slug(bool hasParent)
    {
        var repository = new CapturingEventRepository();
        var handler = new CreateCategoryCommandHandler(
            new CreateCategoryCommandValidator(),
            repository);
        var tenantId = Guid.NewGuid();
        Guid? parentId = hasParent ? Guid.NewGuid() : null;
        const string name = "Books";
        const string slug = "books";

        var result = await handler.Handle(
            new CreateCategoryCommand(tenantId, parentId, name, slug),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.NotNull(repository.Aggregate);
        Assert.Equal(tenantId, repository.Aggregate.TenantId);
        Assert.Equal(parentId, repository.Aggregate.ParentId);
        Assert.Equal(name, repository.Aggregate.Name);
        Assert.Equal(slug, repository.Aggregate.Slug);

        var createdEvent = Assert.IsType<CategoryCreatedEvent>(Assert.Single(repository.Events));
        Assert.Equal(tenantId, createdEvent.TenantId);
        Assert.Equal(parentId, createdEvent.ParentId);
        Assert.Equal(name, createdEvent.Name);
        Assert.Equal(slug, createdEvent.Slug);
    }

    [Fact]
    public void Created_event_maps_all_category_fields_to_the_mongo_read_model()
    {
        var mapper = new MapperConfiguration(configuration =>
            configuration.AddMaps(typeof(MongoDbReadModelSyncFactory).Assembly)).CreateMapper();
        var tenantId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var timestamp = DateTime.UtcNow;
        var createdEvent = new CategoryCreatedEvent
        {
            CategoryId = Guid.NewGuid(),
            TenantId = tenantId,
            ParentId = parentId,
            Name = "Books",
            Slug = "books",
            Timestamp = timestamp
        };

        var dto = mapper.Map<CategoryDto>(createdEvent);

        Assert.Equal(createdEvent.CategoryId, dto.Id);
        Assert.Equal(tenantId, dto.TenantId);
        Assert.Equal(parentId, dto.ParentId);
        Assert.Equal("Books", dto.Name);
        Assert.Equal("books", dto.Slug);
        Assert.Equal(timestamp, dto.CreatedAt);
        Assert.Equal(timestamp, dto.UpdatedAt);
    }

    [Fact]
    public void Replaying_legacy_empty_parent_id_preserves_root_category_semantics()
    {
        var payload = JsonSerializer.Serialize(new
        {
            CategoryId = Guid.NewGuid(),
            TenantId = Guid.Empty,
            ParentId = Guid.Empty,
            Name = "Legacy root",
            Slug = "legacy-root",
            Timestamp = DateTime.UtcNow
        });
        var createdEvent = JsonSerializer.Deserialize<CategoryCreatedEvent>(payload);
        Assert.NotNull(createdEvent);

        var category = new Category();
        category.Project(createdEvent);

        Assert.Null(category.ParentId);
        Assert.Equal("Legacy root", category.Name);
        Assert.Equal("legacy-root", category.Slug);
    }

    private sealed class CapturingEventRepository : IEventRepository
    {
        public Category? Aggregate { get; private set; }
        public IDomainEvent[] Events { get; private set; } = [];

        public Task<T?> FindAsync<T>(Guid id, ulong? version = null, CancellationToken cancellationToken = default)
            where T : class, IAggregate => throw new NotSupportedException();

        public Task<ulong> AddAsync<T>(Guid id, T aggregate, CancellationToken cancellationToken = default)
            where T : class, IAggregate
        {
            Aggregate = Assert.IsType<Category>(aggregate);
            Events = [.. aggregate.PendingEvents];
            return Task.FromResult(0UL);
        }

        public Task<ulong> UpdateAsync<T>(
            Guid id,
            T aggregate,
            ulong? expectedRevision = null,
            CancellationToken cancellationToken = default)
            where T : class, IAggregate => throw new NotSupportedException();

        public Task<ulong> DeleteAsync<T>(
            Guid id,
            T aggregate,
            ulong? expectedRevision = null,
            CancellationToken cancellationToken = default)
            where T : class, IAggregate => throw new NotSupportedException();
    }
}
