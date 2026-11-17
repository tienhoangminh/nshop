namespace nShop.Inventory.Infrastructure.Publishing;

public sealed class UnsupportedIntegrationEventException(string eventType)
    : Exception($"Unknown Inventory integration event type '{eventType}'.");
