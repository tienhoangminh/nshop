using Microsoft.EntityFrameworkCore;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace nShop.Inventory.IntegrationTests;

public sealed class PostgreSqlFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:16-alpine")
        .WithDatabase("inventory")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync() => await _container.StartAsync();

    public async Task DisposeAsync() => await _container.DisposeAsync();

    public InventoryDbContext CreateDbContext(
        Guid tenantId,
        IInventoryTenantContext? tenantContext = null)
    {
        var options = new DbContextOptionsBuilder<InventoryDbContext>()
            .UseNpgsql(_container.GetConnectionString())
            .Options;

        return new InventoryDbContext(options, tenantContext ?? new TestTenantContext(tenantId));
    }

    private sealed class TestTenantContext(Guid tenantId) : IInventoryTenantContext
    {
        public Guid TenantId { get; } = tenantId;
    }
}

[CollectionDefinition(Name)]
public sealed class PostgreSqlCollection : ICollectionFixture<PostgreSqlFixture>
{
    public const string Name = "PostgreSQL";
}
