using nShop.Catalog.Api.Handlers.Commands;

namespace nShop.Catalog.Api;

internal partial class CatalogApi
{
    public override async Task<GrpcCreateCategoryResponse> CreateCategory(GrpcCreateCategoryRequest request, ServerCallContext context)
    {
        var command = new CreateCategoryCommand(
            ParseGuid(request.TenantId, nameof(request.TenantId)),
            ParseOptionalGuid(request.ParentId, nameof(request.ParentId)),
            request.Name,
            request.Slug);

        var result = await mediator.Send(command);
        if (!result.IsSuccess || result.Value == null)
        {
            if (result.IsSuccess)
            {
                throw new RpcException(new Status(StatusCode.Internal, "Create category returned no result."));
            }

            throw CreateRpcException(result.Status, result.Errors);
        }

        return new GrpcCreateCategoryResponse { CategoryId = result.Value.Id.ToString() };
    }

    public override async Task<GrpcUpdateCategoryResponse> UpdateCategory(GrpcUpdateCategoryRequest request, ServerCallContext context)
    {
        var categoryId = ParseGuid(request.CategoryId, nameof(request.CategoryId));
        var parentId = ParseOptionalGuid(request.ParentId, nameof(request.ParentId));

        var command = new UpdateCategoryCommand(
            categoryId,
            parentId,
            request.Name,
            request.Slug
            );

        var result = await mediator.Send(command);

        if (result.IsSuccess)
        {
            return new GrpcUpdateCategoryResponse
            {
            };
        }
        throw CreateRpcException(result.Status, result.Errors);
    }

    public override async Task<GrpcFindCategoryByIdResponse> FindCategoryById(GrpcFindCategoryByIdRequest request, ServerCallContext context)
    {
        var categoryId = ParseGuid(request.CategoryId, nameof(request.CategoryId));

        var findResult = await categoryDtoReader.FindByIdAsync(categoryId);

        if (findResult == null)
            throw new RpcException(new Status(StatusCode.NotFound, "Category not found"));

        return new GrpcFindCategoryByIdResponse
        {
            Category = mapper.Map<GrpcCategory>(findResult)
        };

    }

    public async override Task<GrpcPublishCategoryResponse> PublishCategory(GrpcPublishCategoryRequest request, ServerCallContext context)
    {
        var categoryId = ParseGuid(request.CategoryId, nameof(request.CategoryId));

        var command = new PublishCategoryCommand()
        {
            CategoryId = categoryId
        };

        var result = await mediator.Send(command);

        if (result.IsSuccess)
        {
            return new GrpcPublishCategoryResponse
            {
            };
        }
        throw CreateRpcException(result.Status, result.Errors);
    }
    public async override Task<GrpcUnpublishCategoryResponse> UnpublishCategory(GrpcUnpublishCategoryRequest request, ServerCallContext context)
    {
        var categoryId = ParseGuid(request.CategoryId, nameof(request.CategoryId));

        var command = new UnpublishCategoryCommand()
        {
            CategoryId = categoryId
        };

        var result = await mediator.Send(command);

        if (result.IsSuccess)
        {
            return new GrpcUnpublishCategoryResponse
            {
            };
        }
        throw CreateRpcException(result.Status, result.Errors);
    }
}