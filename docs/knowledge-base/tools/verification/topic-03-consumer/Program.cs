// Verification harness for learning Topic 03 (docs/knowledge-base/learning/03-kafka-consumers-retry-dlq.md).
// It runs the production KafkaPullServiceWorker with a fake IConsumer whose Consume() blocks the way the Confluent
// consumer does when no message is available. It changes no production code.
// Run it from this folder:
//   dotnet restore --configfile nuget.config; dotnet run --no-restore
using System.Reflection;
using Confluent.Kafka;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using nShop.Infrastructure.KafkaPullService;

var ok = 0; var total = 0;
void Report(string id, bool pass, string detail) { total++; if (pass) ok++; Console.WriteLine($"[{(pass ? "CONFIRMED" : "NOT CONFIRMED")}] {id}: {detail}"); }

ConsumerConfig? captured = null;
var consumer = DispatchProxy.Create<IConsumer<string, string>, BlockingConsumer>();
var opts = Options.Create(new KafkaPullServiceWorkerOptions { ServiceName = "h", BootstrapServers = "unused:9092", GroupId = "g", Topic = "t", DlqTopic = "t-dlq" });
var worker = new KafkaPullServiceWorker(opts, DispatchProxy.Create<IMediator, NoMediator>(), NullLoggerFactory.Instance,
    cfg => { captured = cfg; return consumer; },
    _ => DispatchProxy.Create<IProducer<string, string>, NoProducer>());

// C1: StartAsync runs ExecuteAsync synchronously up to the first blocking Consume(), so startup does not return while the topic is idle
var startTask = Task.Run(() => worker.StartAsync(CancellationToken.None));
var finished = await Task.WhenAny(startTask, Task.Delay(2000)) == startTask;
Report("C1 StartAsync blocks while Consume() waits for a message", !finished, $"StartAsync completed within 2 s = {finished}; blocked thread = {BlockingConsumer.BlockedThread}");
var stop = Task.Run(() => worker.StopAsync(CancellationToken.None));
await Task.WhenAny(stop, Task.Delay(3000)); await Task.Delay(500);
Report("C1b direct StopAsync before StartAsync returned does NOT cancel Consume() (BackgroundService._executeTask is still null)",
    stop.IsCompleted && !startTask.IsCompleted, $"stopCompleted={stop.IsCompleted}; startStillBlocked={!startTask.IsCompleted}");

// C1c: a real generic Host links ApplicationStopping into the StartAsync token, so StopApplication unblocks startup
{
    var builder = Host.CreateApplicationBuilder();
    
    builder.Services.AddSingleton<IHostedService>(_ => new KafkaPullServiceWorker(opts, DispatchProxy.Create<IMediator, NoMediator>(), NullLoggerFactory.Instance,
        _ => DispatchProxy.Create<IConsumer<string, string>, BlockingConsumer>(), _ => DispatchProxy.Create<IProducer<string, string>, NoProducer>()));
    using var host = builder.Build();
    var hostStart = Task.Run(() => host.StartAsync());
    var startedWithin2s = await Task.WhenAny(hostStart, Task.Delay(2000)) == hostStart;
    var appStarted = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStarted.IsCancellationRequested;
    host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
    var unblocked = await Task.WhenAny(hostStart, Task.Delay(5000)) == hostStart;
    Report("C1c real Host: StartAsync blocked, ApplicationStarted not raised; StopApplication unblocks it",
        !startedWithin2s && !appStarted && unblocked, $"hostStartedWithin2s={startedWithin2s}; ApplicationStartedRaised={appStarted}; unblockedAfterStopApplication={unblocked}");
}
// C2: effective consumer configuration (unset values fall back to librdkafka defaults)
Report("C2 consumer config", captured is { EnableAutoCommit: false, EnableAutoOffsetStore: false, AutoOffsetReset: AutoOffsetReset.Earliest }
        && captured.MaxPollIntervalMs is null && captured.SessionTimeoutMs is null && captured.PartitionAssignmentStrategy is null,
    $"group={captured?.GroupId}; autoCommit={captured?.EnableAutoCommit}; autoOffsetStore={captured?.EnableAutoOffsetStore}; reset={captured?.AutoOffsetReset}; maxPollInterval={captured?.MaxPollIntervalMs?.ToString() ?? "default"}; sessionTimeout={captured?.SessionTimeoutMs?.ToString() ?? "default"}; assignment={captured?.PartitionAssignmentStrategy?.ToString() ?? "default"}; librdkafka={Library.VersionString}");

Console.WriteLine($"SUMMARY: {ok}/{total} confirmed");

public class BlockingConsumer : DispatchProxy
{
    public static string BlockedThread = "-";
    protected override object? Invoke(MethodInfo? m, object?[]? a)
    {
        switch (m!.Name)
        {
            case "Consume" when a is [CancellationToken ct]:
                BlockedThread = Environment.CurrentManagedThreadId.ToString();
                ct.WaitHandle.WaitOne();
                ct.ThrowIfCancellationRequested();
                return null;
            case "Subscribe": case "Close": case "Dispose": return null;
            default: throw new NotSupportedException(m.Name);
        }
    }
}
public class NoMediator : DispatchProxy { protected override object? Invoke(MethodInfo? m, object?[]? a) => throw new NotSupportedException(m!.Name); }
public class NoProducer : DispatchProxy { protected override object? Invoke(MethodInfo? m, object?[]? a) => m!.Name is "Dispose" ? null : throw new NotSupportedException(m.Name); }


