namespace nShop.Infrastructure.KafkaPullService;

public enum KafkaFailureCategory
{
    Permanent,
    Retryable,
    Unclassified
}

public static class KafkaFailureClassifier
{
    public static KafkaFailureCategory Classify(Exception exception)
    {
        var failure = exception is AggregateException aggregate
            ? aggregate.Flatten().InnerExceptions.FirstOrDefault() ?? exception
            : exception;

        return failure switch
        {
            InvalidDataException or System.Text.Json.JsonException => KafkaFailureCategory.Permanent,
            _ => KafkaFailureCategory.Unclassified
        };
    }
}
