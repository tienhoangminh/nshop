using EventStore.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace nShop.Catalog.Api.Publishing;

public static class CatalogEventRelayExtensions
{
    public static IServiceCollection AddCatalogEventRelays(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<EventRelayOptions>(options =>
        {
            var section = configuration.GetSection(EventRelayOptions.SectionName);
            if (section.Exists())
            {
                section.Bind(options);
            }
        });

        services.AddSingleton(sp =>
        {
            var connectionString = configuration.GetConnectionString("eventstore")
                ?? throw new InvalidOperationException("EventStoreDB connection string 'eventstore' is missing.");
            return new EventStorePersistentSubscriptionsClient(EventStoreClientSettings.Create(connectionString));
        });

        services.AddHostedService<CatalogEventRelayHostedService>();

        return services;
    }
}
