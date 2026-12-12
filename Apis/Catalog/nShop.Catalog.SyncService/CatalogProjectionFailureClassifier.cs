using Elastic.Transport;
using MongoDB.Driver;
using StackExchange.Redis;
using nShop.Catalog.SyncService.MongoDb;

namespace nShop.Catalog.SyncService;

public static class CatalogProjectionFailureClassifier
{
    public static KafkaFailureCategory Classify(Exception exception)
    {
        var failure = exception is AggregateException aggregate
            ? aggregate.Flatten().InnerExceptions.FirstOrDefault() ?? exception
            : exception;

        return failure switch
        {
            InvalidDataException or JsonException => KafkaFailureCategory.Permanent,
            ProjectionRootCreationLegacyException => KafkaFailureCategory.Retryable,
            MongoConnectionException or MongoExecutionTimeoutException
                or RedisConnectionException or RedisTimeoutException
                or TransportException => KafkaFailureCategory.Retryable,
            _ => KafkaFailureCategory.Unclassified
        };
    }
}
