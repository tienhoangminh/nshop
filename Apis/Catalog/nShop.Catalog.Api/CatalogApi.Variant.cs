using nShop.Catalog.Api.Handlers.Commands;

namespace nShop.Catalog.Api;

internal partial class CatalogApi
{
    public override async Task<GrpcAddVariantResponse> AddVariant(GrpcAddVariantRequest request,
        ServerCallContext context)
    {
        var command = new AddVariantCommand
        {
            ProductId = ParseGuid(request.ProductId, nameof(request.ProductId)),
            Name = request.Name,
            Sku = request.Sku,
            Price = request.Price,
            DiscountPrice = request.DiscountPrice,
            DimensionValues = request.DimensionValues
                .Select(value => new AddVariantDimensionValue { Name = value.Name, Value = value.Value })
                .ToList()
        };

        var result = await mediator.Send(command);

        if (result.IsSuccess)
        {
            if (result.Value == null)
            {
                throw new RpcException(new Status(StatusCode.Internal, "Add variant returned no result."));
            }

            return new GrpcAddVariantResponse { VariantId = result.Value.VariantId.ToString() };
        }

        throw CreateRpcException(result.Status, result.Errors);
    }

    public override async Task<GrpcUpdateVariantResponse> UpdateVariant(GrpcUpdateVariantRequest request,
        ServerCallContext context)
    {
        var command = new UpdateVariantCommand
        {
            ProductId = ParseGuid(request.ProductId, nameof(request.ProductId)),
            VariantId = ParseGuid(request.VariantId, nameof(request.VariantId)),
            Name = request.Name,
            Sku = request.Sku
        };

        var result = await mediator.Send(command);

        if (result.IsSuccess)
        {
            return new GrpcUpdateVariantResponse();
        }
        else
        {
            throw CreateRpcException(result.Status, result.Errors);
        }
    }

    public override async Task<GrpcUpdateVariantPriceResponse> UpdateVariantPrice(GrpcUpdateVariantPriceRequest request,
        ServerCallContext context)
    {
        var command = new UpdateVariantPriceRequest
        {
            ProductId = ParseGuid(request.ProductId, nameof(request.ProductId)),
            VariantId = ParseGuid(request.VariantId, nameof(request.VariantId)),
            Price = request.Price,
            DiscountPrice = request.DiscountPrice
        };

        var result = await mediator.Send(command);

        if (result.IsSuccess)
        {
            return new GrpcUpdateVariantPriceResponse();
        }
        else
        {
            throw CreateRpcException(result.Status, result.Errors);
        }
    }
}
