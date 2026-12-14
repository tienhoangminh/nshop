// Verification harness for learning Topic 1 (docs/knowledge-base/learning/01-projection-idempotency-ordering-consistency.md).
// It runs the production projection code in-process and fakes only the Kafka client, the MongoDB driver results,
// and the Elasticsearch/Redis network endpoints. It needs no Docker, it is not part of nShop.sln, and it does not change
// any production code.
// Run it from this folder:
//   dotnet restore --configfile nuget.config; dotnet run --no-restore
// Every line is reported as CONFIRMED or NOT CONFIRMED. The scenario IDs (S1..S8) are cited by the learning document.
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using AutoMapper;
using Confluent.Kafka;
using Elastic.Clients.Elasticsearch;
using Elastic.Transport;
using MediatR;
using MediatR.NotificationPublishers;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using nShop.Catalog;
using nShop.Catalog.Client.Abstractions.Dtos;
using nShop.Catalog.DomainEvents;
using nShop.Catalog.Elasticsearch;
using nShop.Catalog.IntegrationEvents;
using nShop.Catalog.SyncService;
using nShop.Catalog.SyncService.Abstractions;
using nShop.Catalog.SyncService.MongoDb;
using nShop.Core;
using nShop.Infrastructure.KafkaPullService;

var results = new List<string>();
void Report(string id, bool ok, string detail) { var line = $"[{(ok ? "CONFIRMED" : "NOT CONFIRMED")}] {id}: {detail}"; results.Add(line); Console.WriteLine(line); }

// S1: KL-11 direct handler — ProductUpdatedEvent routed into creation path
{
    var productId = Guid.NewGuid();
    var handler = new MongoDbReadModelSyncFactory(Fakes.MongoClient(updateModified: 1), NullLoggerFactory.Instance).GetSyncEventHandler();
    var evt = new ProductUpdatedEvent { ProductId = productId, Name = "renamed" };
    Exception? caught = null;
    try { await handler.HandleAsync(evt, new ProjectionEventMetadata(Guid.NewGuid(), productId.ToString(), 1), default); }
    catch (Exception ex) { caught = ex; }
    Report("S1 KL-11 handler", caught is InvalidDataException && Fakes.UpdateCalls == 0 && Fakes.InsertCalls == 0,
        $"exception={caught?.GetType().Name}: '{caught?.Message}'; UpdateOneAsync calls={Fakes.UpdateCalls}; InsertOneAsync calls={Fakes.InsertCalls}");
    var cat = CatalogProjectionFailureClassifier.Classify(caught!);
    Report("S1 KL-11 classification", cat == KafkaFailureCategory.Permanent, $"category={cat}");
}

// S2a: KL-11 + KL-14 through the real worker and real MediatR TaskWhenAllPublisher (real Mongo + real Redis handlers)
{
    Fakes.Reset();
    var productId = Guid.NewGuid();
    var cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddMediatR(cfg => { cfg.RegisterServicesFromAssembly(typeof(EventNotification).Assembly); cfg.NotificationPublisher = new TaskWhenAllPublisher(); });
    services.AddTransient<INotificationHandler<EventNotification>, nShop.Catalog.SyncService.Handlers.ReadModelSyncNotificationHandler>();
    services.AddTransient<INotificationHandler<EventNotification>, nShop.Catalog.SyncService.Handlers.CacheSyncNotificationHandler>();
    services.AddAutoMapper(typeof(CatalogProjectionFailureClassifier).Assembly);
    services.AddSingleton<IDistributedCache>(cache);
    services.AddSingleton<IReadModelSyncFactory>(new MongoDbReadModelSyncFactory(Fakes.MongoClient(updateModified: 1), NullLoggerFactory.Instance));
    await using var sp = services.BuildServiceProvider();

    var evt = new ProductUpdatedEvent { ProductId = productId, Name = "renamed", TenantId = Guid.NewGuid(), Timestamp = DateTime.UtcNow };
    var (consumer, producer, worker) = Fakes.Worker(sp.GetRequiredService<IMediator>(), Fakes.Message(evt, productId.ToString(), 1), maxAttempts: 3);
    await worker.StartAsync(default);
    var committed = await consumer.Committed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    await worker.StopAsync(default);

    var dlq = producer.Messages.Single();
    using var env = JsonDocument.Parse(dlq.Message.Value);
    var category = env.RootElement.GetProperty("failureCategory").GetString();
    var attempts = env.RootElement.GetProperty("processingAttempts").GetInt32();
    var exType = env.RootElement.GetProperty("exceptionType").GetString();
    Report("S2a KL-11 worker -> DLQ", dlq.Topic == "catalog-projection-dlq" && category == "Permanent" && attempts == 1 && exType == typeof(InvalidDataException).FullName && committed.Offset.Value == 8,
        $"dlqTopic={dlq.Topic}; category={category}; attempts={attempts}; exception={exType}; committedOffset={committed.Offset.Value} (source offset 7 skipped); mongoWrites={Fakes.UpdateCalls + Fakes.InsertCalls}");

    var cached = cache.GetString($"{Constant.CachePrefix}{typeof(ProductDto).FullName}:{productId}");
    var cachedDto = cached is null ? null : JsonSerializer.Deserialize<ProductDto>(cached);
    Report("S2a KL-14 divergence: Redis applied the update while Mongo failed", cachedDto?.Name == "renamed",
        $"redisName={cachedDto?.Name}; redisState={cachedDto?.State}; redisVariants={cachedDto?.Variants.Count}; redisProjectionRevision={cachedDto?.ProjectionRevision}");
}

// S2b: KL-12 — which Elasticsearch API does the real ES handler call for ProductUpdatedEvent?
{
    var esCalls = new List<string>();
    var esPort = Fakes.StartFakeElasticsearch("{}"u8.ToArray());
    var esSettings = new ElasticsearchClientSettings(new Uri($"http://127.0.0.1:{esPort}"))
        .DefaultMappingFor<ProductIndexDocument>(m => m.IndexName("productindexdocument"))
        .OnRequestCompleted(d => esCalls.Add($"{d.HttpMethod} {d.Uri.AbsolutePath}"));
    var mapper = new MapperConfiguration(c => c.AddProfile<nShop.Catalog.SyncService.Profiles.DomainEvent2ElasticProfile>()).CreateMapper();
    var es = new nShop.Catalog.SyncService.Handlers.ElasticsearchSyncNotificationHandler(mapper, new ElasticsearchClient(esSettings), NullLogger<nShop.Catalog.SyncService.Handlers.ElasticsearchSyncNotificationHandler>.Instance);
    var pid = Guid.NewGuid();
    try { await es.Handle(new EventNotification(new ProductUpdatedEvent { ProductId = pid, Name = "renamed" }, new ProjectionEventMetadata(Guid.NewGuid(), pid.ToString(), 1)), default); } catch { /* response validation by the harness fake server is irrelevant here */ }
    Report("S2b KL-12 ES update branch unreachable (index API used)", esCalls.Count == 1 && esCalls[0] == $"PUT /productindexdocument/_doc/{pid}",
        $"requests=[{string.Join(", ", esCalls)}] (an _update call would be POST /productindexdocument/_update/{{id}})");
}

// S7: with concurrent handlers, which failure does the worker classify?
foreach (var transientFirst in new[] { true, false })
{
    Fakes.Reset();
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddMediatR(cfg => { cfg.RegisterServicesFromAssembly(typeof(EventNotification).Assembly); cfg.NotificationPublisher = new TaskWhenAllPublisher(); });
    if (transientFirst) services.AddTransient<INotificationHandler<EventNotification>, TransientFailingHandler>();
    services.AddTransient<INotificationHandler<EventNotification>, nShop.Catalog.SyncService.Handlers.ReadModelSyncNotificationHandler>();
    if (!transientFirst) services.AddTransient<INotificationHandler<EventNotification>, TransientFailingHandler>();
    services.AddSingleton<IReadModelSyncFactory>(new MongoDbReadModelSyncFactory(Fakes.MongoClient(), NullLoggerFactory.Instance));
    await using var sp = services.BuildServiceProvider();
    var pid = Guid.NewGuid();
    var (consumer, producer, worker) = Fakes.Worker(sp.GetRequiredService<IMediator>(), Fakes.Message(new ProductUpdatedEvent { ProductId = pid }, pid.ToString(), 1), maxAttempts: 3);
    await worker.StartAsync(default);
    await consumer.Committed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    await worker.StopAsync(default);
    using var env = JsonDocument.Parse(producer.Messages.Single().Message.Value);
    var category = env.RootElement.GetProperty("failureCategory").GetString();
    var expected = transientFirst ? "Unclassified" : "Permanent";
    Report($"S7 classification follows handler order (transient handler registered {(transientFirst ? "before" : "after")} Mongo)", category == expected,
        $"category={category}; attempts={env.RootElement.GetProperty("processingAttempts").GetInt32()}; exception={env.RootElement.GetProperty("exceptionType").GetString()}");
}
// S3: KL-15 — acknowledged update that modifies nothing (duplicate AddToSet / same-value Set)
{
    Fakes.Reset();
    var handler = new MongoDbReadModelSyncFactory(Fakes.MongoClient(updateModified: 0), NullLoggerFactory.Instance).GetSyncEventHandler();
    var pid = Guid.NewGuid();
    foreach (ICatalogEvent e in new ICatalogEvent[]
             {
                 new VariantCreatedEvent { ProductId = pid, VariantId = Guid.NewGuid(), Name = "v" },
                 new VariantPriceChangedEvent { ProductId = pid, VariantId = Guid.NewGuid(), Price = 10 },
                 new ProductPublishedEvent { ProductId = pid },
             })
    {
        Exception? caught = null;
        try { await handler.HandleAsync(e, new ProjectionEventMetadata(Guid.NewGuid(), pid.ToString(), 5), default); }
        catch (Exception ex) { caught = ex; }
        var cat = caught is null ? "none" : CatalogProjectionFailureClassifier.Classify(caught).ToString();
        Report($"S3 KL-15 {e.GetType().Name} with ModifiedCount=0",
            e is ProductPublishedEvent ? caught is null : caught is SyncHandlerException && cat == "Unclassified",
            $"exception={caught?.GetType().Name ?? "none"}; category={cat}");
    }
}

// S4: matched=0 (parent document missing) on a Set-style handler vs AddToSet handler
{
    Fakes.Reset();
    var handler = new MongoDbReadModelSyncFactory(Fakes.MongoClient(updateModified: 0, matched: 0), NullLoggerFactory.Instance).GetSyncEventHandler();
    var pid = Guid.NewGuid();
    Exception? pubEx = null, varEx = null;
    try { await handler.HandleAsync(new ProductPublishedEvent { ProductId = pid }, new ProjectionEventMetadata(Guid.NewGuid(), pid.ToString(), 2), default); } catch (Exception ex) { pubEx = ex; }
    try { await handler.HandleAsync(new VariantCreatedEvent { ProductId = pid, VariantId = Guid.NewGuid() }, new ProjectionEventMetadata(Guid.NewGuid(), pid.ToString(), 2), default); } catch (Exception ex) { varEx = ex; }
    Report("S4 missing root: Set-style silently no-ops, AddToSet-style throws", pubEx is null && varEx is SyncHandlerException,
        $"ProductPublished exception={pubEx?.GetType().Name ?? "none"}; VariantCreated exception={varEx?.GetType().Name}: '{varEx?.Message}'");
}

// S5: existing test Mongo_failure_propagates_from_the_read_model_handler — which exception actually fires?
{
    Fakes.Reset();
    var handler = new MongoDbReadModelSyncFactory(Fakes.MongoClient(throwOnWrite: true), NullLoggerFactory.Instance).GetSyncEventHandler();
    Exception? caught = null;
    try { await handler.HandleAsync(new ProductCreatedEvent { ProductId = Guid.NewGuid() }, new ProjectionEventMetadata(Guid.Parse("11111111-1111-1111-1111-111111111111"), "test-key", 0), default); }
    catch (Exception ex) { caught = ex; }
    Report("S5 test-fixture metadata short-circuits before Mongo", caught is InvalidDataException && Fakes.InsertCalls == 0,
        $"exception={caught?.GetType().Name}: '{caught?.Message}'; InsertOneAsync calls={Fakes.InsertCalls}");

    // Contrast: valid creation metadata reaches Mongo; generic MongoException is Unclassified (not Retryable)
    Fakes.Reset();
    var pid = Guid.NewGuid();
    caught = null;
    try { await handler.HandleAsync(new ProductCreatedEvent { ProductId = pid }, new ProjectionEventMetadata(Guid.NewGuid(), pid.ToString(), 0), default); }
    catch (Exception ex) { caught = ex; }
    Report("S5b valid create reaches Mongo; MongoException classification", caught is MongoException && Fakes.InsertCalls == 1,
        $"exception={caught?.GetType().Name}; category={CatalogProjectionFailureClassifier.Classify(caught!)}; InsertOneAsync calls={Fakes.InsertCalls}");
}

// S6: retry budget of an Unclassified failure through the worker (KL-15 path end-to-end)
{
    Fakes.Reset();
    var handler = new MongoDbReadModelSyncFactory(Fakes.MongoClient(updateModified: 0), NullLoggerFactory.Instance).GetSyncEventHandler();
    var pid = Guid.NewGuid();
    var calls = 0;
    var mediator = Fakes.Mediator(async (n, ct) => { calls++; var en = (EventNotification)n; await handler.HandleAsync((ICatalogEvent)en.Event, en.Metadata!, ct); });
    var evt = new VariantCreatedEvent { ProductId = pid, VariantId = Guid.NewGuid(), Name = "dup" };
    var (consumer, producer, worker) = Fakes.Worker(mediator, Fakes.Message(evt, pid.ToString(), 3), maxAttempts: 3);
    await worker.StartAsync(default);
    await consumer.Committed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    await worker.StopAsync(default);
    using var env = JsonDocument.Parse(producer.Messages.Single().Message.Value);
    Report("S6 KL-15 duplicate VariantCreated -> retried then DLQ", calls == 3 && env.RootElement.GetProperty("failureCategory").GetString() == "Unclassified",
        $"handlerInvocations={calls}; category={env.RootElement.GetProperty("failureCategory").GetString()}; attempts={env.RootElement.GetProperty("processingAttempts").GetInt32()}");
}

// S8: production handler order (same MediatR registration as Apis/Catalog/nShop.Catalog.SyncService/Program.cs)
{
    var services = new ServiceCollection();
    services.AddMediatR(cfg => { cfg.RegisterServicesFromAssembly(typeof(CatalogProjectionFailureClassifier).Assembly); cfg.NotificationPublisher = new TaskWhenAllPublisher(); });
    var order = services.Where(d => d.ServiceType == typeof(INotificationHandler<EventNotification>)).Select(d => d.ImplementationType!.Name).ToList();
    Report("S8 production handler registration order", order.Count == 3, string.Join(" -> ", order));
}

Console.WriteLine();
Console.WriteLine($"SUMMARY: {results.Count(r => r.StartsWith("[CONFIRMED"))}/{results.Count} confirmed");

public sealed class TransientFailingHandler : INotificationHandler<EventNotification>
{
    public Task Handle(EventNotification n, CancellationToken ct) => Task.FromException(new TimeoutException("simulated transient store failure"));
}

public static class Fakes
{
    public static int StartFakeElasticsearch(byte[] body)
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                var buf = new byte[65536]; var read = 0; string req = "";
                while (true)
                {
                    read += await stream.ReadAsync(buf.AsMemory(read));
                    req = Encoding.ASCII.GetString(buf, 0, read);
                    var hdrEnd = req.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (hdrEnd < 0) continue;
                    var m = System.Text.RegularExpressions.Regex.Match(req, @"Content-Length:\s*(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (!m.Success || read >= hdrEnd + 4 + int.Parse(m.Groups[1].Value)) break;
                }
                var head = $"HTTP/1.1 200 OK\r\nX-Elastic-Product: Elasticsearch\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
                await stream.WriteAsync(body);
            }
        });
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }

    public static int UpdateCalls, InsertCalls;
    public static void Reset() { UpdateCalls = 0; InsertCalls = 0; }

    public static IMongoClient MongoClient(long updateModified = 1, long matched = 1, bool throwOnWrite = false)
    {
        var c = DispatchProxy.Create<IMongoClient, ClientProxy>();
        ((ClientProxy)(object)c).Db = () =>
        {
            var d = DispatchProxy.Create<IMongoDatabase, DbProxy>();
            ((DbProxy)(object)d).Modified = updateModified; ((DbProxy)(object)d).Matched = matched; ((DbProxy)(object)d).Throw = throwOnWrite;
            return d;
        };
        return c;
    }

    public class ClientProxy : DispatchProxy
    {
        public Func<IMongoDatabase> Db = null!;
        protected override object? Invoke(MethodInfo? m, object?[]? a) => m!.Name == "GetDatabase" ? Db() : throw new NotSupportedException(m.Name);
    }

    public class DbProxy : DispatchProxy
    {
        public long Modified, Matched; public bool Throw;
        protected override object? Invoke(MethodInfo? m, object?[]? a)
        {
            if (m!.Name != "GetCollection") throw new NotSupportedException(m.Name);
            var t = typeof(CollProxy<>).MakeGenericType(m.GetGenericArguments()[0]);
            var coll = DispatchProxy.Create(m.ReturnType, t);
            t.GetField("Modified")!.SetValue(coll, Modified); t.GetField("Matched")!.SetValue(coll, Matched); t.GetField("Throw")!.SetValue(coll, Throw);
            return coll;
        }
    }

    public class CollProxy<T> : DispatchProxy
    {
        public long Modified, Matched; public bool Throw;
        protected override object? Invoke(MethodInfo? m, object?[]? a)
        {
            switch (m!.Name)
            {
                case "UpdateOneAsync":
                    UpdateCalls++;
                    if (Throw) throw new MongoException("simulated write failure");
                    return Task.FromResult<UpdateResult>(new UpdateResult.Acknowledged(Matched, Modified, null));
                case "InsertOneAsync":
                    InsertCalls++;
                    if (Throw) throw new MongoException("simulated write failure");
                    return Task.CompletedTask;
                default: throw new NotSupportedException(m.Name);
            }
        }
    }

    public static ConsumeResult<string, string> Message(object evt, string key, ulong revision) => new()
    {
        Topic = "catalog-projection", Partition = new Partition(0), Offset = new Offset(7),
        Message = new Message<string, string>
        {
            Key = key, Value = JsonSerializer.Serialize(evt, evt.GetType()),
            Headers = new Headers
            {
                { "event-type", Encoding.UTF8.GetBytes(evt.GetType().FullName!) },
                { "x-event-id", Encoding.UTF8.GetBytes(Guid.NewGuid().ToString()) },
                { "x-stream-id", Encoding.UTF8.GetBytes(key) },
                { "x-stream-revision", Encoding.UTF8.GetBytes(revision.ToString(CultureInfo.InvariantCulture)) },
            }
        }
    };

    public static (ConsumerProxy, ProducerProxy, KafkaPullServiceWorker) Worker(IMediator mediator, ConsumeResult<string, string> msg, int maxAttempts)
    {
        var consumer = DispatchProxy.Create<IConsumer<string, string>, ConsumerProxy>(); var cp = (ConsumerProxy)(object)consumer; cp.Pending.Enqueue(msg);
        var producer = DispatchProxy.Create<IProducer<string, string>, ProducerProxy>(); var pp = (ProducerProxy)(object)producer;
        var opts = Options.Create(new KafkaPullServiceWorkerOptions
        {
            ServiceName = "harness", BootstrapServers = "unused:9092", GroupId = "catalog-api-consumer",
            Topic = "catalog-projection", DlqTopic = "catalog-projection-dlq",
            MaxProcessingAttempts = maxAttempts, RetryInitialBackoffMilliseconds = 1, RetryMaxBackoffMilliseconds = 2,
            ClassifyException = CatalogProjectionFailureClassifier.Classify,
            IsSupportedEventType = t => typeof(ICatalogEvent).IsAssignableFrom(t),
            LoadEventType = t => typeof(SystemStartedIntegrationEvent).Assembly.GetType(t),
        });
        return (cp, pp, new KafkaPullServiceWorker(opts, mediator, NullLoggerFactory.Instance, _ => consumer, _ => producer));
    }

    public class ConsumerProxy : DispatchProxy
    {
        public readonly Queue<ConsumeResult<string, string>> Pending = new();
        public readonly TaskCompletionSource<TopicPartitionOffset> Committed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override object? Invoke(MethodInfo? m, object?[]? a)
        {
            switch (m!.Name)
            {
                case "Consume" when a is [CancellationToken ct]:
                    if (Pending.Count > 0) return Pending.Dequeue();
                    Task.Delay(Timeout.Infinite, ct).Wait(ct); return null;
                case "Commit" when a is [IEnumerable<TopicPartitionOffset> offs]:
                    Committed.TrySetResult(offs.Single()); return null;
                case "Subscribe": case "Close": case "Dispose": return null;
                default: throw new NotSupportedException(m.Name);
            }
        }
    }

    public class ProducerProxy : DispatchProxy
    {
        public readonly List<(string Topic, Message<string, string> Message)> Messages = new();
        protected override object? Invoke(MethodInfo? m, object?[]? a)
        {
            switch (m!.Name)
            {
                case "ProduceAsync" when a is [string topic, Message<string, string> msg, ..]:
                    Messages.Add((topic, msg));
                    return Task.FromResult(new DeliveryResult<string, string> { Topic = topic, Message = msg, Status = PersistenceStatus.Persisted });
                case "Dispose": case "Flush": return m.ReturnType == typeof(int) ? 0 : null;
                default: throw new NotSupportedException(m.Name);
            }
        }
    }

    public static IMediator Mediator(Func<INotification, CancellationToken, Task> publish)
    {
        var m = DispatchProxy.Create<IMediator, MediatorProxy>(); ((MediatorProxy)(object)m).OnPublish = publish; return m;
    }

    public class MediatorProxy : DispatchProxy
    {
        public Func<INotification, CancellationToken, Task> OnPublish = null!;
        protected override object? Invoke(MethodInfo? m, object?[]? a) =>
            m!.Name == "Publish" && a![0] is INotification n ? OnPublish(n, (CancellationToken)a[1]!) : throw new NotSupportedException(m.Name);
    }
}







