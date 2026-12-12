using System.Text;
using System.Text.Json;
using System.Globalization;
using Confluent.Kafka;
using MediatR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using nShop.Core;

namespace nShop.Infrastructure.KafkaPullService;

public class KafkaPullServiceWorker(
    IOptions<KafkaPullServiceWorkerOptions> options,
    IMediator mediator,
    ILoggerFactory loggerFactory,
    Func<ConsumerConfig, IConsumer<string, string>>? consumerFactory = null,
    Func<ProducerConfig, IProducer<string, string>>? producerFactory = null) : BackgroundService
{
    private static readonly JsonSerializerOptions DeadLetterJsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ILogger _logger = string.IsNullOrEmpty(options.Value.ServiceName)
        ? loggerFactory.CreateLogger<KafkaPullServiceWorker>()
        : loggerFactory.CreateLogger(options.Value.ServiceName);
    private readonly KafkaPullServiceWorkerOptions _options = options.Value;
    private readonly Func<ConsumerConfig, IConsumer<string, string>> _consumerFactory =
        consumerFactory ?? (config => new ConsumerBuilder<string, string>(config).Build());
    private readonly Func<ProducerConfig, IProducer<string, string>> _producerFactory =
        producerFactory ?? (config => new ProducerBuilder<string, string>(config).Build());

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var producerConfig = new ProducerConfig
        {
            BootstrapServers = _options.BootstrapServers,
            Acks = Acks.All,
            EnableIdempotence = true
        };

        using var producer = _producerFactory(producerConfig);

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

                _logger.LogInformation("Trying to connect to {BootstrapServers}...", config.BootstrapServers);
                await ConnectAndProcessMessagesAsync(config, [_options.Topic], producer, stoppingToken);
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
        IProducer<string, string> producer,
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

                await ProcessOrDeadLetterMessageAsync(consumeResult, consumer, producer, cancellationToken);
            }
        }
        finally
        {
            consumer.Close();
        }
    }

    private async Task ProcessOrDeadLetterMessageAsync(
        ConsumeResult<string, string> consumeResult,
        IConsumer<string, string> consumer,
        IProducer<string, string> producer,
        CancellationToken cancellationToken)
    {
        var eventType = GetHeaderValue(consumeResult.Message.Headers, "event-type") ?? consumeResult.Message.Key;
        var eventId = GetHeaderValue(consumeResult.Message.Headers, "x-event-id");
        var maxAttempts = _options.MaxProcessingAttempts;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _logger.LogInformation(
                "Processing message {Topic}/{Partition}/{Offset}; event type {EventType}, event id {EventId}, attempt {Attempt}/{MaxAttempts}",
                consumeResult.Topic,
                consumeResult.Partition.Value,
                consumeResult.Offset.Value,
                eventType,
                eventId,
                attempt,
                maxAttempts);

            try
            {
                await ProcessMessageAsync(consumeResult.Message, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var category = (_options.ClassifyException ?? KafkaFailureClassifier.Classify)(exception);
                var shouldRetry = category != KafkaFailureCategory.Permanent && attempt < maxAttempts;

                if (shouldRetry)
                {
                    var delay = GetRetryDelay(attempt);
                    _logger.LogWarning(
                        exception,
                        "Message {Topic}/{Partition}/{Offset} failed with {FailureCategory}; retry attempt {NextAttempt}/{MaxAttempts} in {RetryDelay}",
                        consumeResult.Topic,
                        consumeResult.Partition.Value,
                        consumeResult.Offset.Value,
                        category,
                        attempt + 1,
                        maxAttempts,
                        delay);
                    await Task.Delay(delay, cancellationToken);
                    continue;
                }

                _logger.LogError(
                    exception,
                    "Message {Topic}/{Partition}/{Offset} failed with {FailureCategory}; sending to DLQ after attempt {Attempt}/{MaxAttempts}",
                    consumeResult.Topic,
                    consumeResult.Partition.Value,
                    consumeResult.Offset.Value,
                    category,
                    attempt,
                    maxAttempts);
                await PublishToDlqAsync(
                    consumeResult,
                    producer,
                    category,
                    attempt,
                    exception,
                    eventType,
                    eventId,
                    cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                Commit(consumeResult, consumer);
                return;
            }

            _logger.LogInformation(
                "Projection processing succeeded for {Topic}/{Partition}/{Offset}; event type {EventType}, event id {EventId}",
                consumeResult.Topic,
                consumeResult.Partition.Value,
                consumeResult.Offset.Value,
                eventType,
                eventId);
            Commit(consumeResult, consumer);
            return;
        }
    }

    private async Task PublishToDlqAsync(
        ConsumeResult<string, string> consumeResult,
        IProducer<string, string> producer,
        KafkaFailureCategory category,
        int attempts,
        Exception exception,
        string? eventType,
        string? eventId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var envelope = new DeadLetterEnvelope(
            consumeResult.Topic,
            consumeResult.Partition.Value,
            consumeResult.Offset.Value,
            consumeResult.Message.Key,
            consumeResult.Message.Value,
            consumeResult.Message.Headers?.Select(header => new DeadLetterHeader(
                header.Key,
                header.GetValueBytes() is { } bytes ? Convert.ToBase64String(bytes) : null)).ToArray() ?? [],
            _options.GroupId,
            attempts,
            category.ToString(),
            exception.GetType().FullName ?? exception.GetType().Name,
            exception.Message,
            DateTimeOffset.UtcNow,
            TryGetDeadLetterEventId(consumeResult.Message.Headers),
            GetHeaderValue(consumeResult.Message.Headers, "x-stream-id"),
            TryGetDeadLetterStreamRevision(consumeResult.Message.Headers));
        var deadLetter = new Message<string, string>
        {
            Key = consumeResult.Message.Key,
            Value = JsonSerializer.Serialize(envelope, DeadLetterJsonOptions)
        };

        _logger.LogWarning(
            "Publishing {Topic}/{Partition}/{Offset} to DLQ topic {DlqTopic}; event type {EventType}, event id {EventId}",
            consumeResult.Topic,
            consumeResult.Partition.Value,
            consumeResult.Offset.Value,
            _options.DlqTopic,
            eventType,
            eventId);

        try
        {
            await producer.ProduceAsync(_options.DlqTopic, deadLetter, cancellationToken);
        }
        catch (Exception exceptionDuringPublish)
        {
            _logger.LogError(
                exceptionDuringPublish,
                "DLQ delivery failed for {Topic}/{Partition}/{Offset}; source offset will remain uncommitted",
                consumeResult.Topic,
                consumeResult.Partition.Value,
                consumeResult.Offset.Value);
            throw;
        }

        _logger.LogWarning(
            "DLQ delivery confirmed for {Topic}/{Partition}/{Offset} to {DlqTopic}",
            consumeResult.Topic,
            consumeResult.Partition.Value,
            consumeResult.Offset.Value,
            _options.DlqTopic);
    }

    private void Commit(ConsumeResult<string, string> consumeResult, IConsumer<string, string> consumer)
    {
        var nextOffset = new TopicPartitionOffset(
            consumeResult.TopicPartition,
            consumeResult.Offset + 1);
        consumer.Commit([nextOffset]);
        _logger.LogInformation(
            "Committed source offset {NextOffset} for {Topic}/{Partition}/{Offset}",
            nextOffset.Offset.Value,
            consumeResult.Topic,
            consumeResult.Partition.Value,
            consumeResult.Offset.Value);
    }

    private TimeSpan GetRetryDelay(int failedAttempt)
    {
        var backoff = _options.RetryInitialBackoffMilliseconds * Math.Pow(2, failedAttempt - 1);
        return TimeSpan.FromMilliseconds(Math.Min(backoff, _options.RetryMaxBackoffMilliseconds));
    }

    private async Task ProcessMessageAsync(Message<string, string> message, CancellationToken cancellationToken)
    {
        var metadata = ParseProjectionMetadata(message);
        var typeKey = GetHeaderValue(message.Headers, "event-type") ?? message.Key;
        if (string.IsNullOrWhiteSpace(typeKey))
        {
            throw new InvalidDataException("Message has no event type.");
        }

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

        await mediator.Publish(new EventNotification(evt, metadata), cancellationToken);
    }

    private static ProjectionEventMetadata ParseProjectionMetadata(Message<string, string> message)
    {
        var eventIdValue = GetHeaderValue(message.Headers, "x-event-id");
        if (!Guid.TryParse(eventIdValue, out var eventId))
        {
            throw new InvalidDataException("Message metadata has missing or invalid x-event-id.");
        }

        var streamId = GetHeaderValue(message.Headers, "x-stream-id");
        if (string.IsNullOrWhiteSpace(streamId))
        {
            throw new InvalidDataException("Message metadata has missing or invalid x-stream-id.");
        }

        if (!string.Equals(message.Key, streamId, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Kafka message key '{message.Key}' does not match x-stream-id '{streamId}'.");
        }

        var streamRevisionValue = GetHeaderValue(message.Headers, "x-stream-revision");
        if (!ulong.TryParse(
                streamRevisionValue,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var streamRevision))
        {
            throw new InvalidDataException("Message metadata has missing or invalid x-stream-revision.");
        }

        return new ProjectionEventMetadata(eventId, streamId, streamRevision);
    }

    private Type? GetEventType(string type)
    {
        var t = Type.GetType(type);

        if (t == null && _options.LoadEventType != null)
        {
            t = _options.LoadEventType.Invoke(type);
        }

        t ??= AppDomain.CurrentDomain.GetAssemblies()
            .SelectMany(a => a.GetTypes())
            .FirstOrDefault(t => t.FullName == type);

        if (t != null && _options.IsSupportedEventType is { } isSupported && !isSupported(t))
        {
            throw new InvalidDataException($"Event type '{type}' is not supported by this consumer.");
        }

        return t;
    }

    private static string? GetHeaderValue(Headers? headers, string key) =>
        headers != null && headers.TryGetLastBytes(key, out var bytes)
            ? Encoding.UTF8.GetString(bytes)
            : null;

    private static Guid? TryGetDeadLetterEventId(Headers? headers)
    {
        var value = GetHeaderValue(headers, "x-event-id");
        return Guid.TryParse(value, out var eventId) ? eventId : null;
    }

    private static ulong? TryGetDeadLetterStreamRevision(Headers? headers)
    {
        var value = GetHeaderValue(headers, "x-stream-revision");
        return ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var revision)
            ? revision
            : null;
    }

    private sealed record DeadLetterEnvelope(
        string Topic,
        int Partition,
        long Offset,
        string? Key,
        string? Value,
        IReadOnlyList<DeadLetterHeader> Headers,
        string ConsumerGroup,
        int ProcessingAttempts,
        string FailureCategory,
        string ExceptionType,
        string ErrorMessage,
        DateTimeOffset FailedAtUtc,
        Guid? EventId,
        string? StreamId,
        ulong? StreamRevision);

    private sealed record DeadLetterHeader(string Key, string? ValueBase64);
}
