using MongoDB.Driver.Linq;
using nShop.Catalog.Client.Abstractions.Dtos;
using nShop.Catalog.DomainEvents;
using nShop.Core;

namespace nShop.Catalog.SyncService.MongoDb;

public class MongoDbReadModelSyncEventHandler : IReadModelSyncEventHandler
{
    private readonly IMongoClient mongoDbClient;
    private readonly IMapper mapper;
    private readonly ILogger<MongoDbReadModelSyncEventHandler> logger;

    private readonly IMongoCollection<CategoryDto> categoryCollection;
    private readonly IMongoCollection<ProductDto> productCollection;
    
    public MongoDbReadModelSyncEventHandler(IMongoClient mongoDbClient, string database, IMapper mapper, ILogger<MongoDbReadModelSyncEventHandler> logger)
    {
        this.mongoDbClient = mongoDbClient;
        this.mapper = mapper;
        this.logger = logger;
        
        var db = mongoDbClient.GetDatabase(database);

        categoryCollection = db.GetCollection<CategoryDto>(nameof(CategoryDto));
        productCollection = db.GetCollection<ProductDto>(nameof(ProductDto));
    }
    
    public Task HandleAsync(
        ICatalogEvent @event,
        ProjectionEventMetadata metadata,
        CancellationToken cancellationToken = default)
    {
        logger.LogInformation(
            "Handling Catalog event type {EventType} with event {EventId}, stream {StreamId}, revision {StreamRevision}",
            @event.GetType().Name,
            metadata.EventId,
            metadata.StreamId,
            metadata.StreamRevision);

        return @event switch
        {
            CategoryCreatedEvent categoryCreatedEvent => CreateCategoryAsync(categoryCreatedEvent, cancellationToken),
            CategoryPublishedEvent categoryPublishedEvent => PublishCategoryAsync(categoryPublishedEvent, cancellationToken),
            CategoryUnpublishedEvent categoryUnpublishedEvent => UnpublishCategoryAsync(categoryUnpublishedEvent, cancellationToken),
            CategoryUpdatedEvent categoryUpdatedEvent => UpdateCategoryAsync(categoryUpdatedEvent, cancellationToken),
            ProductUpdatedEvent productUpdatedEvent => UpdateProductAsync(productUpdatedEvent, cancellationToken),
            ProductCreatedEvent productCreatedEvent => CreateProductAsync(productCreatedEvent, cancellationToken),
            ProductPublishedEvent productPublishedEvent => PublishProductAsync(productPublishedEvent, cancellationToken),
            ProductUnpublishedEvent productUnpublishedEvent => UnpublishProductAsync(productUnpublishedEvent, cancellationToken),
            VariationDimensionAddedEvent variationDimensionAddedEvent => AddVariationDimensionAsync(variationDimensionAddedEvent, cancellationToken),
            VariantCreatedEvent variantCreatedEvent => CreateVariant(variantCreatedEvent, cancellationToken),
            VariantUpdatedEvent variantUpdatedEvent => UpdateVariant(variantUpdatedEvent, cancellationToken),
            VariantPriceChangedEvent variantPriceChangedEvent => ChangeVariantPrice(variantPriceChangedEvent, cancellationToken),
            _ => throw new InvalidOperationException($"Unhandled event: {@event}"),
        };
    }
    
    private async Task UnpublishCategoryAsync(CategoryUnpublishedEvent evt, CancellationToken cancellationToken)
    {
        try
        {
            logger.LogInformation("Change state of Category '{id}' to Unpublished", evt.CategoryId);

            await categoryCollection.UpdateOneAsync(p => p.Id == evt.CategoryId, 
                Builders<CategoryDto>.Update
                    .Set(p => p.State, Client.Abstractions.Dtos.CategoryStates.Unpublished),
                cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error while unpublishing category");
            throw;
        }
    }
    
    private async Task PublishCategoryAsync(CategoryPublishedEvent evt, CancellationToken cancellationToken)
    {
        try
        {
            logger.LogInformation("Change state of Category '{id}' to Published", evt.CategoryId);

            await categoryCollection.UpdateOneAsync(p => p.Id == evt.CategoryId, 
                Builders<CategoryDto>.Update
                    .Set(p => p.State, Client.Abstractions.Dtos.CategoryStates.Published),
                cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error while publishing category");
            throw;
        }
    }
    
    private async Task UpdateCategoryAsync(CategoryUpdatedEvent evt, CancellationToken cancellationToken)
    {
        try
        {
            logger.LogInformation("Update category: {id}", evt.CategoryId);
            await categoryCollection.UpdateOneAsync(p => p.Id == evt.CategoryId,
                Builders<CategoryDto>.Update
                    .Set(p => p.Name, evt.Name)
                    .Set(p => p.Slug, evt.Slug)
                    .Set(p => p.ParentId, evt.ParentId)
                    .Set(p => p.UpdatedAt, evt.Timestamp),
                cancellationToken: cancellationToken
            );
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error while updating category");
            throw;
        }
    }
    
    private async Task CreateCategoryAsync(CategoryCreatedEvent evt, CancellationToken cancellationToken)
    {
        try
        {
            var category = mapper.Map<CategoryDto>(evt);

            logger.LogInformation("Create category: {id}", category.Id);
            await categoryCollection.InsertOneAsync(category, cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error while creating category");
            throw;
        }
    }
    
    private async Task UpdateVariant(VariantUpdatedEvent evt, CancellationToken cancellationToken)
    {
        try
        {
            logger.LogInformation("Update variant '{id}'", evt.VariantId);

            var filter = Builders<ProductDto>.Filter.Eq(x => x.Id, evt.ProductId)
                         & Builders<ProductDto>.Filter.ElemMatch(x => x.Variants, Builders<ProductVariantDto>.Filter.Eq(x => x.Id, evt.VariantId));

            var update = Builders<ProductDto>.Update
                .Set(x => x.Variants.FirstMatchingElement().Name, evt.Name)
                .Set(x => x.Variants.FirstMatchingElement().Sku, evt.Sku);

            var result = await productCollection.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);

            if (result.MatchedCount == 0)
            {
                throw new SyncHandlerException($"Product '{evt.ProductId}' not found");
            }

            if (result.ModifiedCount == 0)
            {
                throw new SyncHandlerException($"Variant '{evt.VariantId}' not updated");
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error while updating variant price");
            throw;
        }
    }
    
    private async Task ChangeVariantPrice(VariantPriceChangedEvent evt, CancellationToken cancellationToken)
    {
        try
        {
            logger.LogInformation("Update variant price '{id}' to: {p}, discount price: {dp}", evt.VariantId, evt.Price, evt.DiscountPrice);

            var filter = Builders<ProductDto>.Filter.Eq(x => x.Id, evt.ProductId)
                         & Builders<ProductDto>.Filter.ElemMatch(x => x.Variants, Builders<ProductVariantDto>.Filter.Eq(x => x.Id, evt.VariantId));

            var update = Builders<ProductDto>.Update
                .Set(x => x.Variants.FirstMatchingElement().Price, evt.Price)
                .Set(x => x.Variants.FirstMatchingElement().DiscountPrice, evt.DiscountPrice);
            
            var result = await productCollection.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);

            if (result.MatchedCount == 0)
            {
                throw new SyncHandlerException($"Product '{evt.ProductId}' not found");
            }

            if (result.ModifiedCount == 0)
            {
                throw new SyncHandlerException($"Variant '{evt.VariantId}' not updated");
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error while updating variant price");
            throw;
        }
    }
    
    private async Task CreateVariant(VariantCreatedEvent evt, CancellationToken cancellationToken)
    {
        try
        {
            logger.LogInformation("Add variant {id} to Product '{pid}'", evt.VariantId, evt.ProductId);

            //var product = (await productCollection.FindAsync(p => p.Id == evt.ProductId)).FirstOrDefault();
            //product.Variants.Add(mapper.Map<ProductVariantDto>(evt));

            var result = await productCollection.UpdateOneAsync(p => p.Id == evt.ProductId, 
                Builders<ProductDto>.Update
                    .AddToSet(p => p.Variants, mapper.Map<ProductVariantDto>(evt)),
                cancellationToken: cancellationToken);

            if (result.MatchedCount == 0)
            {
                throw new SyncHandlerException($"Product '{evt.ProductId}' not found");
            }

            if (result.ModifiedCount == 0)
            {
                throw new SyncHandlerException($"Variant '{evt.VariantId}' not added to Product '{evt.ProductId}'");
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error while adding Variants");
            throw;
        }
    }
    
    private async Task AddVariationDimensionAsync(VariationDimensionAddedEvent evt, CancellationToken cancellationToken)
    {
        try
        {
            logger.LogInformation("Add VariationDimension to Product '{id}'", evt.ProductId);

            //var product = (await productCollection.FindAsync(p => p.Id == evt.ProductId)).FirstOrDefault();
            //product.VariationDimensions.Add(mapper.Map<VariationDimensionDto>(evt));

            var result = await productCollection.UpdateOneAsync(p => p.Id == evt.ProductId, 
                Builders<ProductDto>.Update.AddToSet(p => p.VariationDimensions, mapper.Map<VariationDimensionDto>(evt)),
                cancellationToken: cancellationToken
            );

            if (result.MatchedCount == 0)
            {
                throw new SyncHandlerException($"Product '{evt.ProductId}' not found");
            }

            if (result.ModifiedCount == 0)
            {
                throw new SyncHandlerException($"VariationDimension '{evt.Name}' not added to Product '{evt.ProductId}'");
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error while adding VariationDimension");
            throw;
        }
    }
    
    private async Task PublishProductAsync(ProductPublishedEvent evt, CancellationToken cancellationToken)
    {
        try
        {
            logger.LogInformation("Change state of Product '{id}' to Published", evt.ProductId);

            await productCollection.UpdateOneAsync(p => p.Id == evt.ProductId, 
                Builders<ProductDto>.Update
                    .Set(p => p.State, Client.Abstractions.Dtos.ProductStates.Published),
                cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error while publishing product");
            throw;
        }
    }
    
    private async Task UnpublishProductAsync(ProductUnpublishedEvent evt, CancellationToken cancellationToken)
    {
        try
        {
            logger.LogInformation("Change state of Product '{id}' to Unpublished", evt.ProductId);

            await productCollection.UpdateOneAsync(p => p.Id == evt.ProductId, 
                Builders<ProductDto>.Update
                    .Set(p => p.State, Client.Abstractions.Dtos.ProductStates.Unpublished),
                cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error while unpublishing product");
            throw;
        }
    }
    
    private async Task CreateProductAsync(ProductCreatedEvent evt, CancellationToken cancellationToken)
    {
        try
        {
            var product = mapper.Map<ProductDto>(evt);

            logger.LogInformation("Create product: {id}", product.Id);
            await productCollection.InsertOneAsync(product, cancellationToken: cancellationToken);
        }
        catch (Exception ex) {
            logger.LogError(ex, "Error while creating product");
            throw;
        }
    }
    
    private async Task UpdateProductAsync(ProductUpdatedEvent evt, CancellationToken cancellationToken)
    {
        try
        {
            logger.LogInformation("Update product: {id}", evt.ProductId);
            await productCollection.UpdateOneAsync(p => p.Id == evt.ProductId,
                Builders<ProductDto>.Update
                    .Set(p => p.Name, evt.Name)
                    .Set(p => p.Slug, evt.Slug)
                    .Set(p => p.Description, evt.Description)
                    .Set(p => p.CategoryId, evt.CategoryId)
                    .Set(p => p.Tags, evt.Tags)
                    .Set(p => p.Images, evt.Images)
                    .Set(p => p.Groups, evt.Groups)
                    .Set(p => p.UpdatedAt, evt.Timestamp),
                cancellationToken: cancellationToken
            );
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error while update product");
            throw;
        }
    }
}