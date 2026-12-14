// Verification harness for learning Topic 10 (docs/knowledge-base/learning/10-observability-and-operations.md).
// It runs production Inventory code in-process and changes no production code.
// B1 uses a REAL connection failure (PostgreSQL connection string pointing to a closed local port), not a simulated database.
// B2 fakes only the Kafka IProducer.
// Run it from this folder:
//   dotnet restore --configfile nuget.config; dotnet run --no-restore
// Scenario IDs (B1..B2) are cited by the learning document.
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using nShop.Infrastructure.EventBus.Kafka;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Application.IntegrationEvents;
using nShop.Inventory.Infrastructure.Persistence;
using nShop.Inventory.Infrastructure.Persistence.Repositories;
using nShop.Inventory.Infrastructure.Publishing;

var results = new List<bool>();
void Report(string id, bool ok, string detail) { results.Add(ok); Console.WriteLine($"[{(ok ? "CONFIRMED" : "NOT CONFIRMED")}] {id}: {detail}"); }

Dictionary<string, double> ReadGauges()
{
    var values = new Dictionary<string, double>();
    using var listener = new MeterListener();
    listener.InstrumentPublished = (instrument, l) => { if (instrument.Meter.Name == OutboxMetrics.MeterName) l.EnableMeasurementEvents(instrument); };
    listener.SetMeasurementEventCallback<long>((i, v, _, _) => values[i.Name] = v);
    listener.SetMeasurementEventCallback<double>((i, v, _, _) => values[i.Name] = v);
    listener.Start();
    listener.RecordObservableInstruments();
    return values;
}

// B1: the queue-state gauges are refreshed only at the end of a completed batch; a failing claim leaves them frozen
{
    OutboxMetrics.UpdateQueueState(new OutboxMetricsSnapshot(5, DateTimeOffset.UtcNow.AddSeconds(-12), 0, 12));
    var before = ReadGauges();

    var options = new DbContextOptionsBuilder<InventoryDbContext>()
        .UseNpgsql("Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=2")
        .Options;
    using var db = new InventoryDbContext(options, new NoTenant());
    var publisher = new OutboxPublisher(
        new OutboxMessageRepository(db),
        new KafkaEventBus("inventory.events", new FakeProducer().Instance, NullLogger<KafkaEventBus>.Instance),
        NullLogger<OutboxPublisher>.Instance);

    Exception? failure = null;
    try { await publisher.PublishBatchAsync(CancellationToken.None); } catch (Exception ex) { failure = ex; }
    await Task.Delay(TimeSpan.FromSeconds(3));
    var after = ReadGauges();

    var frozen = after["inventory.outbox.pending"] == before["inventory.outbox.pending"]
                 && after["inventory.outbox.oldest_pending_age"] == before["inventory.outbox.oldest_pending_age"];
    Report("B1 claim failure (DB unreachable) leaves pending/oldest_pending_age gauges at their last values",
        failure is not null && frozen,
        $"exception={failure?.GetType().Name}; pending {before["inventory.outbox.pending"]}->{after["inventory.outbox.pending"]}; oldest_pending_age {before["inventory.outbox.oldest_pending_age"]}s->{after["inventory.outbox.oldest_pending_age"]}s after >=3 s of wall time");
}

// B2: an active trace (Activity) is not propagated into Kafka message headers by KafkaEventBus
{
    using var activityListener = new ActivityListener { ShouldListenTo = _ => true, Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded };
    ActivitySource.AddActivityListener(activityListener);
    using var source = new ActivitySource("Topic10Harness");
    using var activity = source.StartActivity("incoming-request");
    var fake = new FakeProducer();
    var bus = new KafkaEventBus("inventory.events", fake.Instance, NullLogger<KafkaEventBus>.Instance);
    await bus.PublishAsync(StockReceivedIntegrationEvent.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1m, Guid.NewGuid(), Guid.NewGuid()));
    var headers = fake.Produced.Single().Message.Headers;
    var hasTraceParent = headers?.Any(h => h.Key is "traceparent" or "tracestate" or "baggage") == true;
    Report("B2 no traceparent/tracestate/baggage header is written while a trace is active",
        activity is not null && activity.TraceId != default && !hasTraceParent,
        $"activeTraceId={activity?.TraceId}; headerCount={headers?.Count ?? 0}");
}

Console.WriteLine($"SUMMARY: {results.Count(r => r)}/{results.Count} confirmed");

sealed class NoTenant : IInventoryTenantContext { public Guid TenantId => Guid.Empty; }

sealed class FakeProducer
{
    public readonly List<(string Topic, Message<string, string> Message)> Produced = new();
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
                return Task.FromResult(new DeliveryResult<string, string> { Topic = topic, Message = msg, Status = PersistenceStatus.Persisted });
            }
            throw new NotSupportedException(m.Name);
        }
    }
}
