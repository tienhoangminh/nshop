// Verification harness for learning Topic 05 (docs/knowledge-base/learning/05-transactional-outbox.md).
// It runs production Inventory code in-process. It does NOT simulate PostgreSQL: locking, SKIP LOCKED, leases,
// and transaction behavior are covered only by the Docker-based tests in Tests/nShop.Inventory.IntegrationTests.
// It fakes only the Kafka IProducer. It changes no production code.
// Run it from this folder:
//   dotnet restore --configfile nuget.config; dotnet run --no-restore
// Scenario IDs (O1..O6) are cited by the learning document.
using System.Reflection;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Logging.Abstractions;
using nShop.Core.IntegrationEvent;
using nShop.Infrastructure.EventBus.Kafka;
using nShop.Inventory.Application.IntegrationEvents;
using nShop.Inventory.Infrastructure.Persistence;
using nShop.Inventory.Infrastructure.Publishing;

var results = new List<bool>();
void Report(string id, bool ok, string detail) { results.Add(ok); Console.WriteLine($"[{(ok ? "CONFIRMED" : "NOT CONFIRMED")}] {id}: {detail}"); }

var tenant = Guid.NewGuid(); var reservation = Guid.NewGuid(); var request = Guid.NewGuid(); var wh = Guid.NewGuid(); var variant = Guid.NewGuid();
IIntegrationEvent[] events =
{
    StockReservedIntegrationEvent.Create(tenant, reservation, request, wh, variant, 2.5m),
    StockReservationReleasedIntegrationEvent.Create(tenant, reservation, request, wh, variant, 2.5m),
    StockReservationFulfilledIntegrationEvent.Create(tenant, reservation, request, wh, variant, 2.5m),
    StockReceivedIntegrationEvent.Create(tenant, wh, variant, 10m, Guid.NewGuid(), Guid.NewGuid()),
};

// O1: the Kafka key is the event type name, and there are no headers (KL-21)
{
    var fake = new FakeProducer();
    var bus = new KafkaEventBus("inventory.events", fake.Instance, NullLogger<KafkaEventBus>.Instance);
    foreach (var e in events) await bus.PublishAsync(e);
    var keys = fake.Produced.Select(p => p.Message.Key).ToList();
    var sameReservationKeys = keys.Take(3).Distinct().Count();
    Report("O1 Kafka key = CLR type name; no headers; topic from config",
        keys.SequenceEqual(events.Select(e => e.GetType().FullName!)) && fake.Produced.All(p => p.Message.Headers is null || p.Message.Headers.Count == 0) && fake.Produced.All(p => p.Topic == "inventory.events"),
        $"keys=[{string.Join(", ", keys.Select(k => k.Split('.').Last()))}]; distinctKeysAcrossWholeStream={keys.Distinct().Count()}; distinctKeysForOneReservation(Reserved,Released,Fulfilled)={sameReservationKeys}; headers={fake.Produced.Sum(p => p.Message.Headers?.Count ?? 0)}");
}

// O2: PublishAsync completes only after the producer's delivery task completes, and an async delivery failure propagates
{
    var fake = new FakeProducer { Gate = new TaskCompletionSource<DeliveryResult<string, string>>(TaskCreationOptions.RunContinuationsAsynchronously) };
    var bus = new KafkaEventBus("inventory.events", fake.Instance, NullLogger<KafkaEventBus>.Instance);
    var publish = bus.PublishAsync(events[0]);
    await Task.Delay(100);
    var pendingBeforeAck = !publish.IsCompleted;
    fake.Gate.SetResult(new DeliveryResult<string, string> { Status = PersistenceStatus.Persisted });
    await publish;
    Report("O2a PublishAsync awaits broker delivery report", pendingBeforeAck && publish.IsCompletedSuccessfully, $"pendingBeforeDeliveryReport={pendingBeforeAck}");

    var failing = new FakeProducer { Gate = new TaskCompletionSource<DeliveryResult<string, string>>(TaskCreationOptions.RunContinuationsAsynchronously) };
    failing.Gate.SetException(new ProduceException<string, string>(new Error(ErrorCode.Local_MsgTimedOut), new DeliveryResult<string, string>()));
    Exception? caught = null;
    try { await new KafkaEventBus("inventory.events", failing.Instance, NullLogger<KafkaEventBus>.Instance).PublishAsync(events[0]); } catch (Exception ex) { caught = ex; }
    Report("O2b async delivery failure propagates to OutboxPublisher (-> RecordFailure)", caught is ProduceException<string, string>, $"exception={caught?.GetType().Name} ({(caught as ProduceException<string, string>)?.Error.Code})");
}

// O3: the batch overload swallows failures (KL-25)
{
    var failing = new FakeProducer { Gate = new TaskCompletionSource<DeliveryResult<string, string>>(TaskCreationOptions.RunContinuationsAsynchronously) };
    failing.Gate.SetException(new ProduceException<string, string>(new Error(ErrorCode.Local_MsgTimedOut), new DeliveryResult<string, string>()));
    Exception? caught = null;
    try { await new KafkaEventBus("inventory.events", failing.Instance, NullLogger<KafkaEventBus>.Instance).PublishAsync(events.Take(2)); } catch (Exception ex) { caught = ex; }
    Report("O3 PublishAsync(IEnumerable) swallows delivery failure", caught is null && failing.Produced.Count == 1, $"exceptionSurfaced={caught is not null}; producedBeforeStop={failing.Produced.Count}");
}

// O4: outbox persistence round-trip through the production deserializer preserves EventId (the consumer-dedup key) and every field
{
    var deserialize = typeof(OutboxPublisher).Assembly.GetType("nShop.Inventory.Infrastructure.Publishing.InventoryIntegrationEventDeserializer")!
        .GetMethod("Deserialize", BindingFlags.Public | BindingFlags.Static)!;
    var details = new List<string>(); var allOk = true;
    foreach (var e in events)
    {
        var row = OutboxMessage.Create(e);
        var back = (IIntegrationEvent)deserialize.Invoke(null, new object[] { row.EventType, row.Payload })!;
        var same = JsonSerializer.Serialize(back, back.GetType()) == row.Payload && back.EventId == e.EventId && row.MessageId == e.EventId
                   && row.CreatedAt == new DateTimeOffset(((IntegrationEvent)e).Timestamp, TimeSpan.Zero);
        allOk &= same; details.Add($"{e.GetType().Name}:{(same ? "ok" : "MISMATCH")}");
    }
    Report("O4 OutboxMessage.Create -> deserializer round-trip (MessageId == EventId, CreatedAt == event Timestamp)", allOk, string.Join("; ", details));
}

// O5: poison classification on the publish path (immediate quarantine vs retry)
{
    var deserialize = typeof(OutboxPublisher).Assembly.GetType("nShop.Inventory.Infrastructure.Publishing.InventoryIntegrationEventDeserializer")!
        .GetMethod("Deserialize", BindingFlags.Public | BindingFlags.Static)!;
    Exception? unknown = null, badJson = null;
    try { deserialize.Invoke(null, new object[] { "Unknown.Inventory.Event", "{}" }); } catch (TargetInvocationException ex) { unknown = ex.InnerException; }
    try { deserialize.Invoke(null, new object[] { typeof(StockReservedIntegrationEvent).FullName!, "{invalid" }); } catch (TargetInvocationException ex) { badJson = ex.InnerException; }
    Report("O5 unknown type / invalid JSON raise the exception types that OutboxPublisher quarantines immediately",
        unknown is UnsupportedIntegrationEventException && badJson is JsonException,
        $"unknownType={unknown?.GetType().Name}; invalidJson={badJson?.GetType().BaseType?.Name}/{badJson?.GetType().Name}");
}

// O6: the native librdkafka version that is actually loaded (the version whose documented defaults apply to the bare ProducerConfig)
{
    var bare = new ProducerConfig { BootstrapServers = "localhost:9092" };
    Report("O6 bare Inventory ProducerConfig leaves acks/idempotence/timeout to librdkafka defaults",
        bare.Acks is null && bare.EnableIdempotence is null && bare.MessageTimeoutMs is null,
        $"Acks={bare.Acks?.ToString() ?? "unset"}; EnableIdempotence={bare.EnableIdempotence?.ToString() ?? "unset"}; MessageTimeoutMs={bare.MessageTimeoutMs?.ToString() ?? "unset"}; loaded librdkafka={Library.VersionString}");
}

Console.WriteLine($"SUMMARY: {results.Count(r => r)}/{results.Count} confirmed");

sealed class FakeProducer
{
    public readonly List<(string Topic, Message<string, string> Message)> Produced = new();
    public TaskCompletionSource<DeliveryResult<string, string>>? Gate;
    public IProducer<string, string> Instance { get; }
    public FakeProducer() { Instance = DispatchProxy.Create<IProducer<string, string>, Proxy>(); ((Proxy)(object)Instance).Owner = this; }

    public class Proxy : DispatchProxy
    {
        public FakeProducer Owner = null!;
        protected override object? Invoke(MethodInfo? m, object?[]? a)
        {
            if (m!.Name == "ProduceAsync" && a is [string topic, Message<string, string> msg, ..])
            {
                Owner.Produced.Add((topic, msg));
                return Owner.Gate?.Task ?? Task.FromResult(new DeliveryResult<string, string> { Topic = topic, Message = msg, Status = PersistenceStatus.Persisted });
            }
            throw new NotSupportedException(m.Name);
        }
    }
}
