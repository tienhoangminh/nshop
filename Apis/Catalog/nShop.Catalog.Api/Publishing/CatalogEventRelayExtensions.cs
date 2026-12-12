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
        services.AddOptions<EventRelayOptions>()
            .Bind(configuration.GetSection(EventRelayOptions.SectionName))
            .Validate(
                options => EventRelayOptions.TryParseStartPosition(options.IntegrationStartFrom, out _),
                $"'{EventRelayOptions.SectionName}:IntegrationStartFrom' is required and must be 'Start', 'End', or an unsigned commit:prepare position.")
            .Validate(
                options => EventRelayOptions.TryParseStartPosition(options.ProjectionStartFrom, out _),
                $"'{EventRelayOptions.SectionName}:ProjectionStartFrom' is required and must be 'Start', 'End', or an unsigned commit:prepare position.")
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.IntegrationGroupName) &&
                           !string.IsNullOrWhiteSpace(options.ProjectionGroupName) &&
                           !options.IntegrationGroupName.Equals(options.ProjectionGroupName, StringComparison.Ordinal),
                $"'{EventRelayOptions.SectionName}' must configure two non-empty, distinct subscription group names.")
            .ValidateOnStart();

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
