using Confluent.Kafka;
using EventStore.Client;
using nShop.Catalog.Api.Publishing;

namespace nShop.Catalog.IntegrationTests.Relay;

public static class TestEventHelper
{
    public static ResolvedEvent CreateResolvedEvent(
        string streamId,
        Guid eventUuid,
        string eventType,
        byte[] data,
        ulong streamRevision = 0)
    {
        var record = new EventRecord(
            streamId,
            EventStore.Client.Uuid.FromGuid(eventUuid),
            new StreamPosition(streamRevision),
            Position.Start,
            new Dictionary<string, string>
            {
                { "type", eventType },
                { "created", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString() },
                { "content-type", "application/json" }
            },
            data,
            ReadOnlyMemory<byte>.Empty
        );
        return new ResolvedEvent(record, null, 0);
    }
}

public class CapturingSubscriptionContext : IPersistentSubscriptionContext
{
    public List<ResolvedEvent> AcknowledgedEvents { get; } = new();
    public List<(PersistentSubscriptionNakEventAction Action, string Reason, ResolvedEvent Event)> NackedEvents { get; } = new();

    public Task AckAsync(ResolvedEvent resolvedEvent)
    {
        AcknowledgedEvents.Add(resolvedEvent);
        return Task.CompletedTask;
    }

    public Task NackAsync(PersistentSubscriptionNakEventAction action, string reason, ResolvedEvent resolvedEvent)
    {
        NackedEvents.Add((action, reason, resolvedEvent));
        return Task.CompletedTask;
    }
}

public class CapturingKafkaProducer : IProducer<string, string>
{
    public List<Message<string, string>> ProducedMessages { get; } = new();
    public string? LastTopic { get; private set; }
    public bool ShouldFail { get; set; }
    public string FailureReason { get; set; } = "Kafka connection timeout";

    public Task<DeliveryResult<string, string>> ProduceAsync(string topic, Message<string, string> message, CancellationToken cancellationToken = default)
    {
        if (ShouldFail)
        {
            var error = new Error(ErrorCode.Local_Transport, FailureReason);
            throw new ProduceException<string, string>(error, new DeliveryResult<string, string> { Message = message });
        }

        LastTopic = topic;
        ProducedMessages.Add(message);
        return Task.FromResult(new DeliveryResult<string, string>
        {
            Topic = topic,
            Partition = new Partition(0),
            Offset = new Offset(ProducedMessages.Count),
            Message = message,
            Status = PersistenceStatus.Persisted
        });
    }

    public int Poll(TimeSpan timeout) => 0;
    public void InitTransactions(TimeSpan timeout) { }
    public void BeginTransaction() { }
    public void CommitTransaction(TimeSpan timeout) { }
    public void CommitTransaction() { }
    public void AbortTransaction(TimeSpan timeout) { }
    public void AbortTransaction() { }
    public void SendOffsetsToTransaction(IEnumerable<TopicPartitionOffset> offsets, IConsumerGroupMetadata groupMetadata, TimeSpan timeout) { }

    public void Produce(string topic, Message<string, string> message, Action<DeliveryReport<string, string>>? deliveryHandler = null) => throw new NotImplementedException();
    public void Produce(TopicPartition topicPartition, Message<string, string> message, Action<DeliveryReport<string, string>>? deliveryHandler = null) => throw new NotImplementedException();
    public Task<DeliveryResult<string, string>> ProduceAsync(TopicPartition topicPartition, Message<string, string> message, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public void Flush(CancellationToken cancellationToken = default) { }
    public int Flush(TimeSpan timeout) => 0;
    public void Dispose() { }
    public int AddBrokers(string brokers) => 0;
    public void SetSaslCredentials(string username, string password) { }
    public Handle Handle => null!;
    public string Name => "CapturingKafkaProducer";
}
