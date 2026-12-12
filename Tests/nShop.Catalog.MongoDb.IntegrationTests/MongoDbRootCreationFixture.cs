using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;
using Testcontainers.MongoDb;

namespace nShop.Catalog.MongoDb.IntegrationTests;

public sealed class MongoDbRootCreationFixture : IAsyncLifetime
{
    public MongoDbContainer Container { get; } = new MongoDbBuilder("mongo:7.0").Build();
    public IMongoClient Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        BsonSerializer.RegisterSerializer(
            new GuidSerializer(GuidRepresentation.Standard));

        await Container.StartAsync();
        Client = new MongoClient(Container.GetConnectionString());
    }

    public async Task DisposeAsync()
    {
        if (Client is not null)
        {
            await Client.DropDatabaseAsync(DatabaseName);
        }

        await Container.DisposeAsync();
    }

    public const string DatabaseName = "CatalogMongoDbRootCreationTests";

    public IMongoDatabase Database =>
        Client.GetDatabase(DatabaseName);

    public async Task ResetDatabaseAsync()
    {
        await Client.DropDatabaseAsync(DatabaseName);
    }
}

[CollectionDefinition(Name)]
public sealed class MongoDbRootCreationCollection
    : ICollectionFixture<MongoDbRootCreationFixture>
{
    public const string Name = "MongoDB root creation";
}
