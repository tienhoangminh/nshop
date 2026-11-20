using EventStore.Client;
using Grpc.Core;
using Microsoft.Extensions.Logging;

namespace nShop.Catalog.Api.Publishing;

public class EventStorePersistentSubscriptionWorker
{
    private readonly string _groupName;
    private readonly EventStorePersistentSubscriptionsClient _client;
    private readonly Func<PersistentSubscription, ResolvedEvent, CancellationToken, Task> _eventHandler;
    private readonly EventRelayOptions _options;
    private readonly ILogger _logger;

    public EventStorePersistentSubscriptionWorker(
        string groupName,
        EventStorePersistentSubscriptionsClient client,
        Func<PersistentSubscription, ResolvedEvent, CancellationToken, Task> eventHandler,
        EventRelayOptions options,
        ILogger logger)
    {
        _groupName = groupName ?? throw new ArgumentNullException(nameof(groupName));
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
        var startPosition = ParseStartPosition(_options.StartFrom);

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
            _logger.LogInformation("Created EventStoreDB persistent subscription group {GroupName} to $all starting from {StartFrom}", _groupName, _options.StartFrom);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.AlreadyExists ||
                                      ex.Status.Detail.Contains("already exists", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogDebug("EventStoreDB persistent subscription group {GroupName} already exists", _groupName);
        }
        catch (Exception ex) when (ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogDebug("EventStoreDB persistent subscription group {GroupName} already exists", _groupName);
        }
    }

    private static IPosition ParseStartPosition(string? startFrom)
    {
        if (string.IsNullOrWhiteSpace(startFrom) || startFrom.Equals("Start", StringComparison.OrdinalIgnoreCase))
        {
            return Position.Start;
        }

        if (startFrom.Equals("End", StringComparison.OrdinalIgnoreCase))
        {
            return Position.End;
        }

        var parts = startFrom.Split(':');
        if (parts.Length == 2 && ulong.TryParse(parts[0], out var commit) && ulong.TryParse(parts[1], out var prepare))
        {
            return new Position(commit, prepare);
        }

        return Position.Start;
    }
}
