using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Aspire.MongoDB.Driver;

namespace nShop.Catalog.ReadModels.MongoDb;

public static class CatalogMongoReadModelRegistrationExtensions
{
    public static IHostApplicationBuilder AddCatalogMongoReadModelReaders(
        this IHostApplicationBuilder builder,
        string connectionName,
        string database)
    {
        builder.AddMongoDBClient(connectionName);

        builder.Services.AddTransient<IReadModelSyncDataReader<ProductDto>>(services =>
            new MongoDbReadModelSyncDataReader<ProductDto>(
                services.GetRequiredService<IMongoClient>(),
                database,
                services.GetRequiredService<ILogger<MongoDbReadModelSyncDataReader<ProductDto>>>()));
        builder.Services.AddTransient<IReadModelSyncDataReader<CategoryDto>>(services =>
            new MongoDbReadModelSyncDataReader<CategoryDto>(
                services.GetRequiredService<IMongoClient>(),
                database,
                services.GetRequiredService<ILogger<MongoDbReadModelSyncDataReader<CategoryDto>>>()));

        return builder;
    }
}
