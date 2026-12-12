namespace nShop.Infrastructure.KafkaPullService;

public class KafkaPullServiceWorkerOptions
{
    public required string ServiceName { get; set; }
    public required string BootstrapServers { get; set; }
    public required string GroupId { get; set; }
    public required string Topic { get; set; }
    public required string DlqTopic { get; set; }
    /// <summary>The total processing attempts, including the initial attempt.</summary>
    public int MaxProcessingAttempts { get; set; } = 3;
    public int RetryInitialBackoffMilliseconds { get; set; } = 250;
    public int RetryMaxBackoffMilliseconds { get; set; } = 5000;
    public Func<string, Type?>? LoadEventType { get; set; }
    public Func<Type, bool>? IsSupportedEventType { get; set; }
    public Func<Exception, KafkaFailureCategory>? ClassifyException { get; set; }
}