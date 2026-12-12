using System.Text.Json;
using Confluent.Kafka;
using MediatR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace nShop.Infrastructure.KafkaPullService;

public class KafkaPullServiceWorker(
    IOptions<KafkaPullServiceWorkerOptions> options,
    IMediator mediator,
    ILoggerFactory loggerFactory,
    Func<ConsumerConfig, IConsumer<string, string>>? consumerFactory = null) : BackgroundService
{
    private readonly ILogger _logger = string.IsNullOrEmpty(options.Value.ServiceName)
        ? loggerFactory.CreateLogger<KafkaPullServiceWorker>()
        : loggerFactory.CreateLogger(options.Value.ServiceName);
    private readonly KafkaPullServiceWorkerOptions _options = options.Value;
    private readonly Func<ConsumerConfig, IConsumer<string, string>> _consumerFactory =
        consumerFactory ?? (config => new ConsumerBuilder<string, string>(config).Build());

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                _logger.LogInformation("Connection to Kafka...");

                var config = new ConsumerConfig
                {
                    BootstrapServers = _options.BootstrapServers,
                    GroupId = _options.GroupId,
                    AutoOffsetReset = AutoOffsetReset.Earliest,
                    EnableAutoCommit = false,
                    EnableAutoOffsetStore = false
                };

                _logger.LogInformation("Trying to connect to {bs}...", config.BootstrapServers);
                await ConnectAndProcessMessagesAsync(config, [_options.Topic], stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Consumer exited unexpectedly. Uncommitted messages will be replayed.");
            }

            if (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    private async Task ConnectAndProcessMessagesAsync(
        ConsumerConfig config,
        string[] topics,
        CancellationToken cancellationToken)
    {
        using var consumer = _consumerFactory(config);
        consumer.Subscribe(topics);

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var consumeResult = consumer.Consume(cancellationToken);
                if (consumeResult.Message == null)
                {
                    continue;
                }

                _logger.LogInformation("Consumed message from {TopicPartitionOffset}", consumeResult.TopicPartitionOffset);

                await ProcessMessageAsync(consumeResult.Message, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                var nextOffset = new TopicPartitionOffset(
                    consumeResult.TopicPartition,
                    consumeResult.Offset + 1);
                consumer.Commit([nextOffset]);
            }
        }
        finally
        {
            consumer.Close();
        }
    }

    private async Task ProcessMessageAsync(Message<string, string> message, CancellationToken cancellationToken)
    {
        var typeKey = message.Headers != null && message.Headers.TryGetLastBytes("event-type", out var typeBytes)
            ? System.Text.Encoding.UTF8.GetString(typeBytes)
            : message.Key;

        var eventType = GetEventType(typeKey);
        if (eventType == null)
        {
            throw new InvalidDataException($"Event type '{typeKey}' could not be resolved.");
        }

        var evt = JsonSerializer.Deserialize(message.Value, eventType);
        if (evt == null)
        {
            throw new InvalidDataException($"Message for event type '{typeKey}' deserialized to null.");
        }

        _logger.LogInformation("Processing event {event}", evt);
        await mediator.Publish(new EventNotification(evt), cancellationToken);
    }

    private Type? GetEventType(string type)
    {
        var t = Type.GetType(type);

        if (t == null && _options.LoadEventType != null)
        {
            t = _options.LoadEventType.Invoke(type);
        }

        return t ?? AppDomain.CurrentDomain.GetAssemblies()
            .SelectMany(a => a.GetTypes())
            .FirstOrDefault(t => t.FullName == type);
    }
}
