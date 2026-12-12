using nShop.Catalog.DomainEvents;

namespace nShop.Catalog.Api.Publishing;

internal static class CatalogEventTypeClassifier
{
    private static readonly string CatalogEventNamespacePrefix = $"{typeof(ICatalogEvent).Namespace}.";

    public static bool IsCatalogOwned(string eventType) =>
        eventType.StartsWith(CatalogEventNamespacePrefix, StringComparison.Ordinal);
}
