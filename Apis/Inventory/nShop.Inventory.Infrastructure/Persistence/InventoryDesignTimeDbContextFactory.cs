using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using nShop.Inventory.Application.Abstractions;

namespace nShop.Inventory.Infrastructure.Persistence;

public sealed class InventoryDesignTimeDbContextFactory : IDesignTimeDbContextFactory<InventoryDbContext>
{
    public InventoryDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("INVENTORY_DB_CONNECTION")
                               ?? throw new InvalidOperationException(
                                   "Set INVENTORY_DB_CONNECTION to the target PostgreSQL connection string before running EF tooling.");
        var options = new DbContextOptionsBuilder<InventoryDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        return new InventoryDbContext(options, new DesignTimeTenantContext());
    }

    private sealed class DesignTimeTenantContext : IInventoryTenantContext
    {
        public Guid TenantId => Guid.Empty;
    }
}
