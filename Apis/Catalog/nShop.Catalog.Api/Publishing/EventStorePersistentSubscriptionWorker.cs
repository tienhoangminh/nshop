using EventStore.Client;
using Grpc.Core;
using Microsoft.Extensions.Logging;

namespace nShop.Catalog.Api.Publishing;

public class EventStorePersistentSubscriptionWorker
{
    private readonly string _groupName;
    private readonly string? _startFrom;
    private readonly EventStorePersistentSubscriptionsClient _client;
    private readonly Func<PersistentSubscription, ResolvedEvent, CancellationToken, Task> _eventHandler;
    private readonly EventRelayOptions _options;
    private readonly ILogger _logger;

    public EventStorePersistentSubscriptionWorker(
        string groupName,
        string? startFrom,
        EventStorePersistentSubscriptionsClient client,
        Func<PersistentSubscription, ResolvedEvent, CancellationToken, Task> eventHandler,
        EventRelayOptions options,
        ILogger logger)
    {
        _groupName = groupName ?? throw new ArgumentNullException(nameof(groupName));
        _startFrom = startFrom;
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _eventHandler = eventHandler ?? throw new ArgumentNullException(nameof(eventHandler));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string GroupName => _groupName;

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Starting persistent subscription worker for group {GroupName}", _groupName);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await EnsureSubscriptionGroupAsync(stoppingToken);

                var droppedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var registration = stoppingToken.Register(() => droppedTcs.TrySetResult(true));

                using var subscription = await _client.SubscribeToAllAsync(
                    _groupName,
                    async (sub, evt, retryCount, ct) =>
                    {
                        await _eventHandler(sub, evt, ct);
                    },
                    (sub, reason, ex) =>
                    {
                        if (stoppingToken.IsCancellationRequested || reason == SubscriptionDroppedReason.Disposed)
                        {
                            _logger.LogInformation("Persistent subscription group {GroupName} stopped gracefully.", _groupName);
                        }
                        else
                        {
                            _logger.LogWarning(ex, "Persistent subscription group {GroupName} dropped: {Reason}. Reconnecting...", _groupName, reason);
                        }

                        droppedTcs.TrySetResult(true);
                    },
                    bufferSize: _options.BufferSize,
                    cancellationToken: stoppingToken
                );

                _logger.LogInformation("Successfully connected persistent subscription for group {GroupName} to $all", _groupName);

                await droppedTcs.Task;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred in persistent subscription group {GroupName}. Reconnecting after delay...", _groupName);
            }

            if (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(_options.ReconnectDelaySeconds), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        _logger.LogInformation("Stopped persistent subscription worker for group {GroupName}", _groupName);
    }

    public async Task EnsureSubscriptionGroupAsync(CancellationToken cancellationToken = default)
    {
        var startPosition = ParseStartPosition(_startFrom);

        var settings = new PersistentSubscriptionSettings(
            resolveLinkTos: false,
            startFrom: startPosition,
            extraStatistics: false,
            messageTimeout: TimeSpan.FromSeconds(_options.MessageTimeoutSeconds),
            maxRetryCount: _options.MaxRetryCount,
            liveBufferSize: 500,
            readBatchSize: 20,
            historyBufferSize: 500,
            checkPointAfter: TimeSpan.FromSeconds(_options.CheckPointAfterSeconds),
            checkPointLowerBound: _options.CheckPointLowerBound,
            checkPointUpperBound: _options.CheckPointUpperBound,
            maxSubscriberCount: 1,
            consumerStrategyName: SystemConsumerStrategies.DispatchToSingle
        );

        try
        {
            await _client.CreateToAllAsync(_groupName, settings, cancellationToken: cancellationToken);
            _logger.LogInformation("Created EventStoreDB persistent subscription group {GroupName} to $all starting from {StartFrom}", _groupName, _startFrom);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.AlreadyExists ||
                                      ex.Status.Detail.Contains("already exists", StringComparison.OrdinalIgnoreCase))
        {
            await LogExistingSubscriptionSettingsAsync(settings, cancellationToken);
        }
        catch (Exception ex) when (ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase))
        {
            await LogExistingSubscriptionSettingsAsync(settings, cancellationToken);
        }
    }

    private async Task LogExistingSubscriptionSettingsAsync(
        PersistentSubscriptionSettings expectedSettings,
        CancellationToken cancellationToken)
    {
        PersistentSubscriptionInfo info;
        try
        {
            info = await _client.GetInfoToAllAsync(_groupName, cancellationToken: cancellationToken);
        }
        catch (NotSupportedException ex)
        {
            _logger.LogWarning(ex,
                "Persistent subscription group {GroupName} already exists. This EventStoreDB server does not expose subscription settings, so configuration drift could not be checked. The existing checkpoint and settings are being reused.",
                _groupName);
            return;
        }

        if (info.Settings is null)
        {
            _logger.LogWarning(
                "Persistent subscription group {GroupName} already exists, but its settings are unavailable. The existing checkpoint is being reused without changing settings.",
                _groupName);
            return;
        }

        var differences = GetSettingDifferences(expectedSettings, info.Settings);
        var startPositionUnverifiable = expectedSettings.StartFrom is not null && info.Settings.StartFrom is null;
        if (differences.Count == 0 && !startPositionUnverifiable)
        {
            _logger.LogInformation(
                "Persistent subscription group {GroupName} already exists with matching settings. Reusing its checkpoint at {Checkpoint}.",
                _groupName, info.Stats.LastCheckpointedEventPosition);
            return;
        }

        if (differences.Count == 0)
        {
            _logger.LogWarning(
                "Persistent subscription group {GroupName} already exists. The server did not report its initial start position, so that setting could not be checked. All reported settings match; checkpoint at {Checkpoint} is preserved.",
                _groupName, info.Stats.LastCheckpointedEventPosition);
            return;
        }

        _logger.LogWarning(
            "Persistent subscription group {GroupName} already exists with configuration drift in {Differences}. Start position could not be verified: {StartPositionUnverifiable}. Existing settings and checkpoint at {Checkpoint} are preserved; no reset or update was performed.",
            _groupName, string.Join(", ", differences), startPositionUnverifiable, info.Stats.LastCheckpointedEventPosition);
    }

    private static List<string> GetSettingDifferences(
        PersistentSubscriptionSettings expected,
        PersistentSubscriptionSettings actual)
    {
        var differences = new List<string>();

        if (actual.StartFrom is not null && !Equals(expected.StartFrom, actual.StartFrom)) differences.Add(nameof(expected.StartFrom));
        if (expected.ResolveLinkTos != actual.ResolveLinkTos) differences.Add(nameof(expected.ResolveLinkTos));
        if (expected.ExtraStatistics != actual.ExtraStatistics) differences.Add(nameof(expected.ExtraStatistics));
        if (expected.MessageTimeout != actual.MessageTimeout) differences.Add(nameof(expected.MessageTimeout));
        if (expected.MaxRetryCount != actual.MaxRetryCount) differences.Add(nameof(expected.MaxRetryCount));
        if (expected.LiveBufferSize != actual.LiveBufferSize) differences.Add(nameof(expected.LiveBufferSize));
        if (expected.ReadBatchSize != actual.ReadBatchSize) differences.Add(nameof(expected.ReadBatchSize));
        if (expected.HistoryBufferSize != actual.HistoryBufferSize) differences.Add(nameof(expected.HistoryBufferSize));
        if (expected.CheckPointAfter != actual.CheckPointAfter) differences.Add(nameof(expected.CheckPointAfter));
        if (expected.CheckPointLowerBound != actual.CheckPointLowerBound) differences.Add(nameof(expected.CheckPointLowerBound));
        if (expected.CheckPointUpperBound != actual.CheckPointUpperBound) differences.Add(nameof(expected.CheckPointUpperBound));
        if (expected.MaxSubscriberCount != actual.MaxSubscriberCount) differences.Add(nameof(expected.MaxSubscriberCount));
        if (expected.ConsumerStrategyName != actual.ConsumerStrategyName) differences.Add(nameof(expected.ConsumerStrategyName));

        return differences;
    }

    private static IPosition ParseStartPosition(string? startFrom)
    {
        if (EventRelayOptions.TryParseStartPosition(startFrom, out var position) && position is not null)
        {
            return position;
        }

        throw new InvalidOperationException(
            $"Invalid or missing EventStoreDB persistent subscription start position '{startFrom}'. Use 'Start', 'End', or an unsigned commit:prepare position.");
    }
}
