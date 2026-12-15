using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using nShop.Inventory.Application.IntegrationEvents;

namespace nShop.Inventory.IntegrationTests;

internal static class InventorySideEffectAssertions
{
    public static async Task AssertNoReceiveSideEffectsAsync(
        PostgreSqlFixture fixture,
        Guid tenantId)
    {
        await using var dbContext = fixture.CreateDbContext(tenantId);
        Assert.Empty(await dbContext.StockBalances.ToListAsync());
        Assert.Empty(await dbContext.StockReservations.ToListAsync());
        Assert.Empty(await dbContext.StockMovements.ToListAsync());
        Assert.Empty(await dbContext.InventoryOperationRequests.ToListAsync());
        await AssertNoStockReceivedOutboxAsync(fixture, tenantId);
    }

    public static async Task AssertSingleReceiveSideEffectsAsync(
        PostgreSqlFixture fixture,
        Guid tenantId,
        decimal expectedOnHand)
    {
        await using var dbContext = fixture.CreateDbContext(tenantId);
        Assert.Equal(expectedOnHand, (await dbContext.StockBalances.SingleAsync()).OnHandQuantity);
        Assert.Single(await dbContext.StockMovements.ToListAsync());
        Assert.Single(await dbContext.InventoryOperationRequests.ToListAsync());

        var outboxMessages = await dbContext.OutboxMessages
            .Where(message => message.EventType == typeof(StockReceivedIntegrationEvent).FullName)
            .ToListAsync();
        Assert.Single(outboxMessages, message =>
            JsonSerializer.Deserialize<StockReceivedIntegrationEvent>(message.Payload)!.TenantId == tenantId);
    }

    public static async Task AssertNoStockReceivedOutboxAsync(
        PostgreSqlFixture fixture,
        Guid tenantId)
    {
        await using var dbContext = fixture.CreateDbContext(tenantId);
        var outboxMessages = await dbContext.OutboxMessages
            .Where(message => message.EventType == typeof(StockReceivedIntegrationEvent).FullName)
            .ToListAsync();
        Assert.DoesNotContain(outboxMessages, message =>
            JsonSerializer.Deserialize<StockReceivedIntegrationEvent>(message.Payload)!.TenantId == tenantId);
    }
}
