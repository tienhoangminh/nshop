using nShop.Catalog.Api.Handlers.Commands;

namespace nShop.Catalog.Api;

internal partial class CatalogApi
{
    public override async Task<GrpcCreateProductResponse> CreateProduct(GrpcCreateProductRequest request, ServerCallContext context)
    {
        var command = new CreateProductCommand(
            request.Name,
            request.Description,
            ParseGuid(request.CategoryId, nameof(request.CategoryId)),
            request.Price,
            request.Tags,
            request.Slug,
            request.Images,
            ParseGuids(request.Groups, nameof(request.Groups)),
            ParseGuid(request.TenantId, nameof(request.TenantId)));

        var result = await mediator.Send(command);

        if (result.IsSuccess)
        {
            if (result.Value == null)
                throw new RpcException(new Status(StatusCode.Internal, "Invalid state: result.Value == null"));

            return new GrpcCreateProductResponse() { ProductId = result.Value.ProductId.ToString() };
        }
        else
        {
            throw CreateRpcException(result.Status, result.Errors);
        }
    }

    public override async Task<GrpcUpdateProductResponse> UpdateProduct(GrpcUpdateProductRequest request, ServerCallContext context)
    {
        var command = new UpdateProductCommand
        {
            ProductId = ParseGuid(request.ProductId, nameof(request.ProductId)),
            CategoryId = ParseGuid(request.CategoryId, nameof(request.CategoryId)),
            Name = request.Name,
            Description = request.Description,
            Tags = [.. request.Tags],
            Slug = request.Slug,
            Images = [.. request.Images],
            Groups = ParseGuids(request.Groups, nameof(request.Groups))
        };

        var result = await mediator.Send(command);

        if (result.IsSuccess)
        {
            return new GrpcUpdateProductResponse();
        }
        else
        {
            throw CreateRpcException(result.Status, result.Errors);
        }
    }

    public override async Task<GrpcFindProductByIdResponse> FindProductById(GrpcFindProductByIdRequest request, ServerCallContext context)
    {
        var productId = ParseGuid(request.ProductId, nameof(request.ProductId));

        var findResult = await productDtoReader.FindByIdAsync(productId);

        if (findResult == null)
            throw new RpcException(new Status(StatusCode.NotFound, "Product not found"));

        try
        {
            var product = mapper.Map<GrpcProduct>(findResult);

            return new GrpcFindProductByIdResponse
            {
                Product = product
            };
        }
        catch (Exception ex) {
            logger.LogError(ex, "Error mapping product");
            throw new RpcException(new Status(StatusCode.Internal, ex.Message));
        }
    }

    public override async Task<GrpcPublishProductResponse> PublishProduct(GrpcPublishProductRequest request, ServerCallContext context)
    {
        var command = new PublishProductCommand { ProductId = ParseGuid(request.ProductId, nameof(request.ProductId)) };

        var result = await mediator.Send(command);

        if (result.IsSuccess)
        {
            return new GrpcPublishProductResponse();
        }
        else
        {
            throw CreateRpcException(result.Status, result.Errors);
        }
    }

    public override async Task<GrpcUnpublishProductResponse> UnpublishProduct(GrpcUnpublishProductRequest request, ServerCallContext context)
    {
        var command = new UnpublishProductCommand { ProductId = ParseGuid(request.ProductId, nameof(request.ProductId)) };

        var result = await mediator.Send(command);

        if (result.IsSuccess)
        {
            return new GrpcUnpublishProductResponse();
        }
        else
        {
            throw CreateRpcException(result.Status, result.Errors);
        }
    }
}