using Confluent.Kafka;
using EventStore.Client;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using nShop.Core;

namespace nShop.Catalog.Api.Publishing;

public class CatalogEventRelayHostedService : BackgroundService
{
    private readonly EventStorePersistentSubscriptionsClient _client;
    private readonly IProducer<string, string> _producer;
    private readonly IMapper _mapper;
    private readonly IEventTypeNameMapper _eventTypeNameMapper;
    private readonly EventRelayOptions _options;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<CatalogEventRelayHostedService> _logger;

    public CatalogEventRelayHostedService(
        EventStorePersistentSubscriptionsClient client,
        IProducer<string, string> producer,
        IMapper mapper,
        IOptions<EventRelayOptions> options,
        ILoggerFactory loggerFactory)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _producer = producer ?? throw new ArgumentNullException(nameof(producer));
        _mapper = mapper ?? throw new ArgumentNullException(nameof(mapper));
        _eventTypeNameMapper = DefaultEventTypeNameMapper.Instance;
        _options = options?.Value ?? new EventRelayOptions();
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
        _logger = _loggerFactory.CreateLogger<CatalogEventRelayHostedService>();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Initializing Catalog EventStoreDB Persistent Subscription Relays...");

        var integrationHandler = new IntegrationEventRelayHandler(
            _producer,
            _mapper,
            _eventTypeNameMapper,
            _options.IntegrationTopic,
            _loggerFactory.CreateLogger<IntegrationEventRelayHandler>(),
            _options.IntegrationGroupName
        );

        var projectionHandler = new ProjectionEventRelayHandler(
            _producer,
            _eventTypeNameMapper,
            _options.ProjectionTopic,
            _loggerFactory.CreateLogger<ProjectionEventRelayHandler>(),
            _options.ProjectionGroupName
        );

        var integrationWorker = new EventStorePersistentSubscriptionWorker(
            _options.IntegrationGroupName,
            _options.IntegrationStartFrom,
            _client,
            integrationHandler.HandleEventAsync,
            _options,
            _loggerFactory.CreateLogger<EventStorePersistentSubscriptionWorker>()
        );

        var projectionWorker = new EventStorePersistentSubscriptionWorker(
            _options.ProjectionGroupName,
            _options.ProjectionStartFrom,
            _client,
            projectionHandler.HandleEventAsync,
            _options,
            _loggerFactory.CreateLogger<EventStorePersistentSubscriptionWorker>()
        );

        _logger.LogInformation("Starting persistent subscription workers for {IntegrationGroup} and {ProjectionGroup}",
            _options.IntegrationGroupName, _options.ProjectionGroupName);

        // Run both workers independently; a failure or reconnect in one does not block the other
        var integrationTask = integrationWorker.RunAsync(stoppingToken);
        var projectionTask = projectionWorker.RunAsync(stoppingToken);

        await Task.WhenAll(integrationTask, projectionTask);
    }
}
