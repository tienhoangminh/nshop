using EventStore.Client;

namespace nShop.Catalog.Api.Handlers.Commands;

public class UpdateProductCommandHandler : IRequestHandler<UpdateProductCommand, Result>
{
    private readonly IEventRepository eventStore;
    private readonly ILogger<UpdateProductCommandHandler> logger;

    public UpdateProductCommandHandler(IEventRepository eventStore,
        ILogger<UpdateProductCommandHandler> logger)
    {
        this.eventStore = eventStore ?? throw new ArgumentNullException(nameof(eventStore));
        this.logger = logger;
    }

    public async Task<Result> Handle(UpdateProductCommand request, CancellationToken cancellationToken)
    {
        try
        {
            var product =
                await eventStore.FindAsync<Product>(request.ProductId, null, cancellationToken: cancellationToken);
            if (product == null)
            {
                return Result.NotFound();
            }

            product.Update(request.Name, request.Description, request.CategoryId, [.. request.Tags], request.Slug,
                [.. request.Images], [.. request.Groups]);

            await eventStore.UpdateAsync(product.Id, product, cancellationToken: cancellationToken);

            product.ResetEvents();

            return Result.Success();
        }
        catch (WrongExpectedVersionException ex)
        {
            logger.LogWarning(
                ex,
                "Concurrency conflict while updating product {ProductId}",
                request.ProductId
            );

            return Result.Failure(
                new ResultError(
                    "ConcurrencyConflict",
                    "Product has been modified by another request."
                )
            );
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Error updating product {ProductId}",
                request.ProductId
            );

            return Result.Failure(
                new ResultError("UpdateProductError", ex.Message)
            );
        }

    }
}

public class UpdateProductCommand : IRequest<Result>
{
    public Guid ProductId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public Guid CategoryId { get; set; }
    public string[] Tags { get; set; } = [];
    public string Slug { get; set; } = string.Empty;
    public string[] Images { get; set; } = [];
    public Guid[] Groups { get; set; } = [];
}
