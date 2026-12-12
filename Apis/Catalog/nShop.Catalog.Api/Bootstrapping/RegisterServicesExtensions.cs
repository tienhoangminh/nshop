using Aspire.Elastic.Clients.Elasticsearch;
using Confluent.Kafka;
using nShop.Catalog.Api.Publishing;
using nShop.Catalog.Elasticsearch;
using nShop.Catalog.ProjectionBus.Kafka;
using nShop.Catalog.ReadModels.MongoDb;
using nShop.Infrastructure.EventBus.Kafka;
using nShop.Shared;

namespace nShop.Catalog.Api.Bootstrapping;

public static class RegisterServicesExtensions
{
    public static void RegisterServices(this WebApplicationBuilder builder)
    {
        builder.Services.RegisterServices();
        builder.RegisterEventBus();
        builder.RegisterReadModelsAndSearch();
    }
    
    private static void RegisterServices(this IServiceCollection services)
    {
        services.AddGrpc();
        services.AddTransient<CatalogApi>();
        services.AddAutoMapper(typeof(Program).Assembly);
        services.AddMediatR(cfg => {
            cfg.RegisterServicesFromAssembly(typeof(Program).Assembly);
            cfg.RegisterServicesFromAssembly(typeof(Product).Assembly);
        });
        services.AddValidatorsFromAssembly(typeof(RegisterServicesExtensions).Assembly);
    }

    private static void RegisterEventBus(this WebApplicationBuilder builder)
    {
        builder.AddKafkaProducer<string, string>(ServiceConnectionNames.EventBus, settings =>
        {
            settings.Config.Acks = Acks.All;
            settings.Config.EnableIdempotence = true;
        });
        builder.Services.AddKafkaEventBus(ServiceConnectionNames.CatalogEventBusTopic);
        builder.Services.AddKafkaProjectionBus(ServiceConnectionNames.CatalogProjectionBus);
        builder.Services.AddCatalogEventRelays(builder.Configuration);
    }

    private static void RegisterReadModelsAndSearch(this WebApplicationBuilder builder)
    {
        builder.AddCatalogMongoReadModelReaders(ServiceConnectionNames.MongoDb, "Catalog");
        builder.AddElasticsearchClient(
            connectionName: ServiceConnectionNames.Elasticsearch,
            configureClientSettings: settings =>
                settings.DefaultMappingFor<ProductIndexDocument>(mapping =>
                    mapping.IndexName(nameof(ProductIndexDocument).ToLower())));
    }
}