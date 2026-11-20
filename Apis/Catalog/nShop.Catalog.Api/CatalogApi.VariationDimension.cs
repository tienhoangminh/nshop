using nShop.Catalog.Api.Handlers.Commands;
using nShop.Catalog.Client.Abstractions.Dtos;

namespace nShop.Catalog.Api;

internal partial class CatalogApi
{
    public override async Task<GrpcAddVariationDimensionsResponse> AddVariationDimensions(
        GrpcAddVariationDimensionsRequest request, ServerCallContext context)
    {
        var productId = ParseGuid(request.ProductId, nameof(request.ProductId));

        var command = new AddVariationDimensionsCommand()
        {
            ProductId = productId,
            Dimensions = request.Dimensions.Select(d => new VariationDimensionDto()
            {
                Name = d.Name,
                DisplayName = d.DisplayName,
                DisplayStyle = d.DisplayStyle switch
                {
                    GrpcVariationDimensionDisplayStyles.Text => VariationDisplayStyles.Text,
                    GrpcVariationDimensionDisplayStyles.Color => VariationDisplayStyles.Color,
                    _ => throw new RpcException(new Status(
                        StatusCode.InvalidArgument,
                        $"Invalid display style for dimension '{d.Name}'"))
                },
                Values = [.. d.Values]
            }).ToArray()

        };

        var result = await mediator.Send(command);

        if (result.IsSuccess)
        {
            return new GrpcAddVariationDimensionsResponse
            {
            };
        }

        throw CreateRpcException(result.Status, result.Errors);
    }
}
