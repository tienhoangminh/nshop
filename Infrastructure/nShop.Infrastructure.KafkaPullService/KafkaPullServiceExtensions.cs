using Microsoft.Extensions.DependencyInjection;

namespace nShop.Infrastructure.KafkaPullService;

public static class KafkaPullServiceExtensions
{
    public static void UseKafkaPullServiceWorker(this IServiceCollection services, Action<KafkaPullServiceWorkerOptions> configureOptions)
    {
        services.AddOptions<KafkaPullServiceWorkerOptions>()
            .Configure(configureOptions)
            .Validate(options => !string.IsNullOrWhiteSpace(options.BootstrapServers), "Kafka bootstrap servers are required.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.GroupId), "Kafka consumer group is required.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.Topic), "Kafka source topic is required.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.DlqTopic), "Kafka DLQ topic is required.")
            .Validate(options => options.Topic != options.DlqTopic, "Kafka source and DLQ topics must differ.")
            .Validate(options => options.MaxProcessingAttempts > 0, "Maximum processing attempts must be greater than zero.")
            .Validate(options => options.MaxProcessingAttempts <= 100, "Maximum processing attempts cannot exceed 100.")
            .Validate(options => options.RetryInitialBackoffMilliseconds >= 0, "Initial retry backoff cannot be negative.")
            .Validate(options => options.RetryMaxBackoffMilliseconds >= options.RetryInitialBackoffMilliseconds,
                "Maximum retry backoff must be greater than or equal to the initial backoff.")
            .ValidateOnStart();
        services.AddHostedService<KafkaPullServiceWorker>();
    }
}