namespace nShop.Catalog.SyncService.Handlers;

public class ElasticsearchSyncNotificationHandler : INotificationHandler<EventNotification>
{
    private readonly IMapper mapper;
    private readonly ElasticsearchClient client;
    private readonly ILogger<ElasticsearchSyncNotificationHandler> logger;

    public ElasticsearchSyncNotificationHandler(IMapper mapper, ElasticsearchClient client,
        ILogger<ElasticsearchSyncNotificationHandler> logger)
    {
        this.mapper = mapper;
        this.client = client;
        this.logger = logger;
    }

    public async Task Handle(EventNotification notification, CancellationToken cancellationToken)
    {
        if (notification.Metadata is null)
        {
            throw new InvalidDataException("Projection event metadata is missing.");
        }

        if (notification.Event is ProductCreatedEvent productCreatedEvent)
        {
            logger.LogInformation("Index product: {k}", productCreatedEvent.ProductId);
            var doc = mapper.Map<ProductIndexDocument>(productCreatedEvent);
            var response = await client.IndexAsync(doc, cancellationToken: cancellationToken);

            EnsureSuccessfulResponse(response.IsValidResponse, response.ElasticsearchServerError,
                $"index product {productCreatedEvent.ProductId}");
        }
        else if (notification.Event is ProductUpdatedEvent productUpdatedEvent)
        {
            logger.LogInformation("Update product index: {k}", productUpdatedEvent.ProductId);
            var doc = mapper.Map<ProductIndexDocument>(productUpdatedEvent);
            var response = await client.UpdateAsync<ProductIndexDocument, ProductIndexDocument>(
                IndexName.From<ProductIndexDocument>(),
                productUpdatedEvent.ProductId,
                d => d.Doc(doc),
                cancellationToken);

            EnsureSuccessfulResponse(response.IsValidResponse, response.ElasticsearchServerError,
                $"update product index {productUpdatedEvent.ProductId}");
        }
        else if (notification.Event is ProductDeletedEvent productDeletedEvent)
        {
            logger.LogInformation("Delete product index: {k}", productDeletedEvent.ProductId);
            var response = await client.DeleteAsync(
                productDeletedEvent.ProductId,
                cancellationToken: cancellationToken);

            EnsureSuccessfulResponse(response.IsValidResponse, response.ElasticsearchServerError,
                $"delete product index {productDeletedEvent.ProductId}");
        }
        else
        {
            logger.LogWarning("Unsupported event type: {eventType}", notification.Event.GetType().Name);
        }
    }

    private void EnsureSuccessfulResponse(bool isValidResponse, object? serverError, string operation)
    {
        if (isValidResponse)
        {
            return;
        }

        var message = $"Elasticsearch failed to {operation}: {serverError}";
        logger.LogError("{Message}", message);
        throw new InvalidOperationException(message);
    }
}
