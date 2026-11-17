using System.Text.Json;
using nShop.Inventory.Application.IntegrationEvents;

namespace nShop.Inventory.Infrastructure.Publishing;

internal static class InventoryIntegrationEventDeserializer
{
    public static nShop.Core.IntegrationEvent.IIntegrationEvent Deserialize(string eventType, string payload)
    {
        if (eventType == typeof(StockReservedIntegrationEvent).FullName)
        {
            return Deserialize<StockReservedIntegrationEvent>(payload);
        }

        if (eventType == typeof(StockReservationReleasedIntegrationEvent).FullName)
        {
            return Deserialize<StockReservationReleasedIntegrationEvent>(payload);
        }

        if (eventType == typeof(StockReservationFulfilledIntegrationEvent).FullName)
        {
            return Deserialize<StockReservationFulfilledIntegrationEvent>(payload);
        }

        if (eventType == typeof(StockReceivedIntegrationEvent).FullName)
        {
            return Deserialize<StockReceivedIntegrationEvent>(payload);
        }

        throw new UnsupportedIntegrationEventException(eventType);
    }

    private static T Deserialize<T>(string payload)
        where T : class =>
        JsonSerializer.Deserialize<T>(payload)
        ?? throw new JsonException($"Could not deserialize Inventory integration event '{typeof(T).Name}'.");
}
