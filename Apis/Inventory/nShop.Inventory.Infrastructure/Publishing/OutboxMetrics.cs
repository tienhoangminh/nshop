using System.Diagnostics.Metrics;
using nShop.Inventory.Infrastructure.Persistence;

namespace nShop.Inventory.Infrastructure.Publishing;

public static class OutboxMetrics
{
    public const string MeterName = "nShop.Inventory.Outbox";

    private static readonly Meter Meter = new(MeterName);
    private static readonly Counter<long> PublishedCounter =
        Meter.CreateCounter<long>("inventory.outbox.publish.success");
    private static readonly Counter<long> FailedCounter =
        Meter.CreateCounter<long>("inventory.outbox.publish.failure");
    private static readonly Counter<long> RetryCounter =
        Meter.CreateCounter<long>("inventory.outbox.retry");
    private static readonly Counter<long> QuarantinedCounter =
        Meter.CreateCounter<long>("inventory.outbox.quarantined");
    private static readonly Histogram<double> ProcessingDuration =
        Meter.CreateHistogram<double>("inventory.outbox.publish.duration", "ms");
    private static readonly ObservableGauge<long> PendingGauge =
        Meter.CreateObservableGauge("inventory.outbox.pending", () => Interlocked.Read(ref _pendingCount));
    private static readonly ObservableGauge<double> OldestPendingAgeGauge =
        Meter.CreateObservableGauge(
            "inventory.outbox.oldest_pending_age",
            () => Interlocked.Read(ref _oldestPendingAgeMilliseconds) / 1000d,
            "s");
    private static readonly ObservableGauge<long> QuarantinedGauge =
        Meter.CreateObservableGauge(
            "inventory.outbox.quarantined.count",
            () => Interlocked.Read(ref _quarantinedCount));

    private static long _pendingCount;
    private static long _oldestPendingAgeMilliseconds;
    private static long _quarantinedCount;

    public static void RecordPublished() => PublishedCounter.Add(1);

    public static void RecordFailure() => FailedCounter.Add(1);

    public static void RecordRetry() => RetryCounter.Add(1);

    public static void RecordQuarantined() => QuarantinedCounter.Add(1);

    public static void RecordProcessingDuration(double milliseconds) =>
        ProcessingDuration.Record(milliseconds);

    public static void UpdateQueueState(OutboxMetricsSnapshot snapshot)
    {
        Interlocked.Exchange(ref _pendingCount, snapshot.PendingCount);
        Interlocked.Exchange(
            ref _oldestPendingAgeMilliseconds,
            (long)(snapshot.OldestPendingAgeSeconds * 1000));
        Interlocked.Exchange(ref _quarantinedCount, snapshot.QuarantinedCount);
    }
}
