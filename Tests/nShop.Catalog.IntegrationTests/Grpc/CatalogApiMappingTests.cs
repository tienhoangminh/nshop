using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using AutoMapper;
using Grpc.Core;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using nShop.Catalog.Api;
using nShop.Catalog.Api.AutoMapperProfiles;
using nShop.Catalog.Api.Handlers.Commands;
using nShop.Catalog.Client.Abstractions;
using nShop.Catalog.Client.Abstractions.Dtos;
using nShop.Catalog.DomainEvents;
using nShop.Catalog.SyncService.Abstractions;
using nShop.Core.SeedWork.Results;
using ElasticsearchClient = Elastic.Clients.Elasticsearch.ElasticsearchClient;

namespace nShop.Catalog.IntegrationTests.Grpc;

public class CatalogApiMappingTests
{
    [Fact]
    public async Task Category_rpc_requests_are_mapped_to_commands_and_responses()
    {
        var fixture = new ApiFixture();
        var tenantId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();

        var created = await fixture.Api.CreateCategory(new GrpcCreateCategoryRequest
        {
            TenantId = tenantId.ToString(),
            Name = "Category",
            Slug = "category"
        }, null!);
        var createCommand = Assert.IsType<CreateCategoryCommand>(fixture.Recorder.LastRequest);
        Assert.Equal(tenantId, createCommand.TenantId);
        Assert.Null(createCommand.ParentId);
        Assert.Equal("Category", createCommand.Name);
        Assert.Equal("category", createCommand.Slug);
        Assert.Equal(ApiFixture.ResponseId, Guid.Parse(created.CategoryId));

        await fixture.Api.UpdateCategory(new GrpcUpdateCategoryRequest
        {
            CategoryId = categoryId.ToString(),
            ParentId = parentId.ToString(),
            Name = "Updated",
            Slug = "updated"
        }, null!);
        var updateCommand = Assert.IsType<UpdateCategoryCommand>(fixture.Recorder.LastRequest);
        Assert.Equal(categoryId, updateCommand.CategoryId);
        Assert.Equal(parentId, updateCommand.ParentId);
        Assert.Equal("Updated", updateCommand.Name);
        Assert.Equal("updated", updateCommand.Slug);

        await fixture.Api.UpdateCategory(new GrpcUpdateCategoryRequest
        {
            CategoryId = categoryId.ToString(),
            Name = "Root",
            Slug = "root"
        }, null!);
        Assert.Null(Assert.IsType<UpdateCategoryCommand>(fixture.Recorder.LastRequest).ParentId);

        await fixture.Api.PublishCategory(new GrpcPublishCategoryRequest { CategoryId = categoryId.ToString() }, null!);
        Assert.Equal(categoryId, Assert.IsType<PublishCategoryCommand>(fixture.Recorder.LastRequest).CategoryId);
        await fixture.Api.UnpublishCategory(new GrpcUnpublishCategoryRequest { CategoryId = categoryId.ToString() }, null!);
        Assert.Equal(categoryId, Assert.IsType<UnpublishCategoryCommand>(fixture.Recorder.LastRequest).CategoryId);
    }

    [Fact]
    public async Task Product_rpc_requests_are_mapped_to_commands_and_response()
    {
        var fixture = new ApiFixture();
        var tenantId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var groupIds = new[] { Guid.NewGuid(), Guid.NewGuid() };

        var created = await fixture.Api.CreateProduct(new GrpcCreateProductRequest
        {
            TenantId = tenantId.ToString(),
            CategoryId = categoryId.ToString(),
            Name = "Product",
            Description = "Description",
            Price = 19.5,
            Tags = { "tag-a", "tag-b" },
            Slug = "product",
            Images = { "image-a" },
            Groups = { groupIds.Select(id => id.ToString()) }
        }, null!);
        var createCommand = Assert.IsType<CreateProductCommand>(fixture.Recorder.LastRequest);
        Assert.Equal(tenantId, createCommand.TenantId);
        Assert.Equal(categoryId, createCommand.CategoryId);
        Assert.Equal("Product", createCommand.Name);
        Assert.Equal("Description", createCommand.Description);
        Assert.Equal(19.5, createCommand.Price);
        Assert.Equal(new[] { "tag-a", "tag-b" }, createCommand.Tags);
        Assert.Equal("product", createCommand.Slug);
        Assert.Equal(new[] { "image-a" }, createCommand.Images);
        Assert.Equal(groupIds, createCommand.Groups);
        Assert.Equal(ApiFixture.ResponseId, Guid.Parse(created.ProductId));

        var productId = Guid.NewGuid();
        await fixture.Api.UpdateProduct(new GrpcUpdateProductRequest
        {
            ProductId = productId.ToString(),
            CategoryId = categoryId.ToString(),
            Name = "Updated",
            Description = "Updated description",
            Tags = { "one" },
            Slug = "updated",
            Images = { "image-b" },
            Groups = { groupIds.Select(id => id.ToString()) }
        }, null!);
        var updateCommand = Assert.IsType<UpdateProductCommand>(fixture.Recorder.LastRequest);
        Assert.Equal(productId, updateCommand.ProductId);
        Assert.Equal(categoryId, updateCommand.CategoryId);
        Assert.Equal("Updated", updateCommand.Name);
        Assert.Equal("Updated description", updateCommand.Description);
        Assert.Equal(new[] { "one" }, updateCommand.Tags);
        Assert.Equal("updated", updateCommand.Slug);
        Assert.Equal(new[] { "image-b" }, updateCommand.Images);
        Assert.Equal(groupIds, updateCommand.Groups);

        await fixture.Api.PublishProduct(new GrpcPublishProductRequest { ProductId = productId.ToString() }, null!);
        Assert.Equal(productId, Assert.IsType<PublishProductCommand>(fixture.Recorder.LastRequest).ProductId);
        await fixture.Api.UnpublishProduct(new GrpcUnpublishProductRequest { ProductId = productId.ToString() }, null!);
        Assert.Equal(productId, Assert.IsType<UnpublishProductCommand>(fixture.Recorder.LastRequest).ProductId);
    }

    [Fact]
    public async Task Variant_rpc_requests_are_mapped_to_commands_and_add_response_contains_variant_id()
    {
        var fixture = new ApiFixture();
        var productId = Guid.NewGuid();
        var variantId = Guid.NewGuid();

        var addResponse = await fixture.Api.AddVariant(new GrpcAddVariantRequest
        {
            ProductId = productId.ToString(),
            Name = "Large",
            Sku = "SKU-L",
            Price = 12.25,
            DiscountPrice = 10.5,
            DimensionValues = { new GrpcDimensionValue { Name = "Size", Value = "Large" } }
        }, null!);
        var addCommand = Assert.IsType<AddVariantCommand>(fixture.Recorder.LastRequest);
        Assert.Equal(productId, addCommand.ProductId);
        Assert.Equal("Large", addCommand.Name);
        Assert.Equal("SKU-L", addCommand.Sku);
        Assert.Equal(12.25, addCommand.Price);
        Assert.Equal(10.5, addCommand.DiscountPrice);
        Assert.Equal(("Size", "Large"), (addCommand.DimensionValues[0].Name, addCommand.DimensionValues[0].Value));
        Assert.Equal(ApiFixture.ResponseId, Guid.Parse(addResponse.VariantId));

        await fixture.Api.UpdateVariant(new GrpcUpdateVariantRequest
        {
            ProductId = productId.ToString(),
            VariantId = variantId.ToString(),
            Name = "Updated",
            Sku = "SKU-U"
        }, null!);
        var updateCommand = Assert.IsType<UpdateVariantCommand>(fixture.Recorder.LastRequest);
        Assert.Equal(productId, updateCommand.ProductId);
        Assert.Equal(variantId, updateCommand.VariantId);
        Assert.Equal("Updated", updateCommand.Name);
        Assert.Equal("SKU-U", updateCommand.Sku);

        await fixture.Api.UpdateVariantPrice(new GrpcUpdateVariantPriceRequest
        {
            ProductId = productId.ToString(),
            VariantId = variantId.ToString(),
            Price = 15,
            DiscountPrice = 13
        }, null!);
        var priceCommand = Assert.IsType<UpdateVariantPriceRequest>(fixture.Recorder.LastRequest);
        Assert.Equal(productId, priceCommand.ProductId);
        Assert.Equal(variantId, priceCommand.VariantId);
        Assert.Equal(15, priceCommand.Price);
        Assert.Equal(13, priceCommand.DiscountPrice);
    }

    [Fact]
    public async Task Variation_dimensions_map_values_and_reject_unknown_enum_values()
    {
        var fixture = new ApiFixture();
        var productId = Guid.NewGuid();

        await fixture.Api.AddVariationDimensions(new GrpcAddVariationDimensionsRequest
        {
            ProductId = productId.ToString(),
            Dimensions =
            {
                new GrpcVariationDimension
                {
                    Name = "Color",
                    DisplayName = "Colour",
                    DisplayStyle = GrpcVariationDimensionDisplayStyles.Color,
                    Values = { "Red", "Blue" }
                }
            }
        }, null!);

        var command = Assert.IsType<AddVariationDimensionsCommand>(fixture.Recorder.LastRequest);
        Assert.Equal(productId, command.ProductId);
        Assert.Equal("Color", command.Dimensions[0].Name);
        Assert.Equal("Colour", command.Dimensions[0].DisplayName);
        Assert.Equal(VariationDisplayStyles.Color, command.Dimensions[0].DisplayStyle);
        Assert.Equal(new[] { "Red", "Blue" }, command.Dimensions[0].Values);

        var exception = await Assert.ThrowsAsync<RpcException>(() => fixture.Api.AddVariationDimensions(
            new GrpcAddVariationDimensionsRequest
            {
                ProductId = productId.ToString(),
                Dimensions = { new GrpcVariationDimension { DisplayStyle = (GrpcVariationDimensionDisplayStyles)99 } }
            }, null!));
        Assert.Equal(StatusCode.InvalidArgument, exception.StatusCode);
    }

    [Fact]
    public async Task Read_rpc_responses_map_category_product_and_nested_fields()
    {
        var categoryId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var fixture = new ApiFixture(
            category: new CategoryDto { Id = categoryId, TenantId = tenantId, ParentId = parentId, Name = "Category", Slug = "category" },
            product: new ProductDto
            {
                Id = productId,
                TenantId = tenantId,
                CategoryId = categoryId,
                Name = "Product",
                Description = "Description",
                Slug = "product",
                Tags = ["tag"],
                Images = ["image"],
                Groups = [parentId],
                VariationDimensions =
                [
                    new VariationDimensionDto { Name = "Color", DisplayName = "Colour", DisplayStyle = VariationDisplayStyles.Color, Values = ["Red"] }
                ],
                Variants =
                [
                    new ProductVariantDto
                    {
                        Id = variantId,
                        ProductId = productId,
                        Name = "Red",
                        Sku = "SKU",
                        IsDefault = true,
                        Price = 20,
                        DiscountPrice = 18,
                        DimensionValues = [new ProductVariantValueDto { Name = "Color", Value = "Red" }]
                    }
                ]
            });

        var categoryResponse = await fixture.Api.FindCategoryById(
            new GrpcFindCategoryByIdRequest { CategoryId = categoryId.ToString() }, null!);
        Assert.Equal(categoryId.ToString(), categoryResponse.Category.Id);
        Assert.Equal(tenantId.ToString(), categoryResponse.Category.TenantId);
        Assert.Equal(parentId.ToString(), categoryResponse.Category.ParentId);
        Assert.Equal("Category", categoryResponse.Category.Name);
        Assert.Equal("category", categoryResponse.Category.Slug);
        Assert.Null(categoryResponse.Pagination);

        var productResponse = await fixture.Api.FindProductById(
            new GrpcFindProductByIdRequest { ProductId = productId.ToString() }, null!);
        var grpcProduct = productResponse.Product;
        Assert.Equal(productId.ToString(), grpcProduct.Id);
        Assert.Equal(categoryId.ToString(), grpcProduct.CategoryId);
        Assert.Equal(tenantId.ToString(), grpcProduct.TenantId);
        Assert.Equal("Product", grpcProduct.Name);
        Assert.Equal("Description", grpcProduct.Description);
        Assert.Equal("product", grpcProduct.Slug);
        Assert.Equal(new[] { "tag" }, grpcProduct.Tags);
        Assert.Equal(new[] { "image" }, grpcProduct.Images);
        Assert.Equal(new[] { parentId.ToString() }, grpcProduct.Groups);
        Assert.Equal("Color", grpcProduct.VariationDimensions[0].Name);
        Assert.Equal("Colour", grpcProduct.VariationDimensions[0].DisplayName);
        Assert.Equal(GrpcVariationDimensionDisplayStyles.Color, grpcProduct.VariationDimensions[0].DisplayStyle);
        Assert.Equal("", grpcProduct.VariationDimensions[0].DisplayPosition);
        Assert.Equal(new[] { "Red" }, grpcProduct.VariationDimensions[0].Values);
        Assert.Equal(variantId.ToString(), grpcProduct.Variants[0].Id);
        Assert.Equal(productId.ToString(), grpcProduct.Variants[0].ProductId);
        Assert.Equal("Red", grpcProduct.Variants[0].Name);
        Assert.Equal("SKU", grpcProduct.Variants[0].Sku);
        Assert.True(grpcProduct.Variants[0].IsDefault);
        Assert.Equal(20, grpcProduct.Variants[0].Price);
        Assert.Equal(18, grpcProduct.Variants[0].DiscountPrice);
        Assert.Equal("Color", grpcProduct.Variants[0].DimensionValues[0].Name);
        Assert.Equal("Red", grpcProduct.Variants[0].DimensionValues[0].Value);
    }

    [Theory]
    [InlineData("eq", 4)]
    [InlineData("gte", 0)]
    public async Task Fulltext_search_maps_hits_and_only_reports_supported_pagination(string relation, long expectedTotal)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        var productId = Guid.NewGuid();
        var json = JsonSerializer.Serialize(new
        {
            took = 1,
            timed_out = false,
            _shards = new { total = 1, successful = 1, skipped = 0, failed = 0 },
            hits = new
            {
                total = new { value = 4, relation },
                max_score = 1.0,
                hits = new[]
                {
                    new
                    {
                        _index = "productindexdocument",
                        _id = productId.ToString(),
                        _score = 1.0,
                        _source = new { id = productId, name = "Found product" }
                    }
                }
            }
        });
        var server = RespondOnceAsync(listener, json);
        var client = new ElasticsearchClient(
            new Elastic.Clients.Elasticsearch.ElasticsearchClientSettings(
                new Uri($"http://127.0.0.1:{endpoint.Port}")));
        var fixture = new ApiFixture(elasticsearchClient: client);

        var response = await fixture.Api.FulltextSearch(new GrpcFulltextSearchRequest
        {
            Query = "found",
            Paging = new GrpcPaging { Offset = 5, Limit = 2 }
        }, null!);

        await server;
        Assert.Single(response.Products);
        Assert.Equal(productId.ToString(), response.Products[0].ProductId);
        Assert.Equal("Found product", response.Products[0].Name);
        Assert.Equal(5, response.Pagination.Offset);
        Assert.Equal(1, response.Pagination.PageLength);
        Assert.Equal(expectedTotal, response.Pagination.Total);
    }

    [Fact]
    public async Task Invalid_identifiers_and_result_failures_map_to_grpc_statuses()
    {
        var fixture = new ApiFixture();
        var invalidId = await Assert.ThrowsAsync<RpcException>(() => fixture.Api.FindProductById(
            new GrpcFindProductByIdRequest { ProductId = "not-a-guid" }, null!));
        Assert.Equal(StatusCode.InvalidArgument, invalidId.StatusCode);

        var invalidGroupId = await Assert.ThrowsAsync<RpcException>(() => fixture.Api.CreateProduct(
            new GrpcCreateProductRequest
            {
                TenantId = Guid.NewGuid().ToString(),
                CategoryId = Guid.NewGuid().ToString(),
                Groups = { "not-a-guid" }
            }, null!));
        Assert.Equal(StatusCode.InvalidArgument, invalidGroupId.StatusCode);

        fixture.Recorder.ResultStatus = ResultStatus.NotFound;
        var notFound = await Assert.ThrowsAsync<RpcException>(() => fixture.Api.PublishProduct(
            new GrpcPublishProductRequest { ProductId = Guid.NewGuid().ToString() }, null!));
        Assert.Equal(StatusCode.NotFound, notFound.StatusCode);

        fixture.Recorder.ResultStatus = ResultStatus.Invalid;
        var invalid = await Assert.ThrowsAsync<RpcException>(() => fixture.Api.PublishProduct(
            new GrpcPublishProductRequest { ProductId = Guid.NewGuid().ToString() }, null!));
        Assert.Equal(StatusCode.InvalidArgument, invalid.StatusCode);

        fixture.Recorder.ResultStatus = ResultStatus.Failure;
        var internalError = await Assert.ThrowsAsync<RpcException>(() => fixture.Api.PublishProduct(
            new GrpcPublishProductRequest { ProductId = Guid.NewGuid().ToString() }, null!));
        Assert.Equal(StatusCode.Internal, internalError.StatusCode);
    }

    [Fact]
    public async Task Unsupported_rpcs_remain_unimplemented()
    {
        var fixture = new ApiFixture();

        var categories = await Assert.ThrowsAsync<RpcException>(() =>
            fixture.Api.FindCategories(new GrpcFindCategoriesRequest(), null!));
        var products = await Assert.ThrowsAsync<RpcException>(() =>
            fixture.Api.FindProducts(new GrpcFindProductsRequest(), null!));
        var groups = await Assert.ThrowsAsync<RpcException>(() =>
            fixture.Api.UpdateProductGroups(new GrpcUpdateProductGroupsRequest(), null!));

        Assert.Equal(StatusCode.Unimplemented, categories.StatusCode);
        Assert.Equal(StatusCode.Unimplemented, products.StatusCode);
        Assert.Equal(StatusCode.Unimplemented, groups.StatusCode);
    }

    private static async Task RespondOnceAsync(TcpListener listener, string body)
    {
        using var client = await listener.AcceptTcpClientAsync();
        await using var stream = client.GetStream();
        using (var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true))
        {
            string? line;
            do
            {
                line = await reader.ReadLineAsync();
            } while (!string.IsNullOrEmpty(line));
        }

        var payload = Encoding.UTF8.GetBytes(body);
        var headers = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nX-Elastic-Product: Elasticsearch\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(headers);
        await stream.WriteAsync(payload);
    }

    private sealed class ApiFixture
    {
        public static readonly Guid ResponseId = Guid.Parse("10000000-0000-0000-0000-000000000001");

        public ApiFixture(
            CategoryDto? category = null,
            ProductDto? product = null,
            ElasticsearchClient? elasticsearchClient = null)
        {
            Mediator = DispatchProxy.Create<IMediator, RecordingMediatorProxy>();
            var proxy = (RecordingMediatorProxy)(object)Mediator;
            proxy.ResultId = ResponseId;
            MapperConfiguration config = new(expression => expression.AddProfile<CatalogReadModel2GrpcProfile>());
            Api = new CatalogApi(
                new TestReader<ProductDto>(product),
                new TestReader<CategoryDto>(category),
                elasticsearchClient ?? new ElasticsearchClient(new Uri("http://127.0.0.1:9200")),
                Mediator,
                config.CreateMapper(),
                NullLogger<CatalogApi>.Instance);
        }

        public CatalogApi Api { get; }
        public IMediator Mediator { get; }
        public RecordingMediatorProxy Recorder => (RecordingMediatorProxy)(object)Mediator;

        private sealed class TestReader<TDto>(TDto? value) : IReadModelSyncDataReader<TDto>
            where TDto : class, IDto
        {
            public Task<TDto?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
                Task.FromResult(value);
        }
    }

    public class RecordingMediatorProxy : DispatchProxy
    {
        public object? LastRequest { get; private set; }
        public Guid ResultId { get; set; }
        public ResultStatus ResultStatus { get; set; } = ResultStatus.Success;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(IMediator.Send))
            {
                throw new NotSupportedException($"Unexpected mediator call: {targetMethod?.Name}");
            }

            LastRequest = args![0];
            var resultType = targetMethod.ReturnType.GetGenericArguments()[0];
            var result = Activator.CreateInstance(resultType)!;
            resultType.GetProperty(nameof(Result.Status))!.SetValue(result, ResultStatus);

            if (ResultStatus == ResultStatus.Success && resultType.IsGenericType)
            {
                var responseType = resultType.GetGenericArguments()[0];
                var value = Activator.CreateInstance(responseType)!;
                var idProperty = responseType.GetProperty("VariantId")
                                 ?? responseType.GetProperty("ProductId")
                                 ?? responseType.GetProperty("Id");
                idProperty?.SetValue(value, ResultId);
                resultType.GetProperty("Value")!.SetValue(result, value);
            }

            var fromResult = typeof(Task).GetMethods()
                .Single(method => method.Name == nameof(Task.FromResult) && method.IsGenericMethod)
                .MakeGenericMethod(resultType);
            return fromResult.Invoke(null, [result]);
        }
    }
}
