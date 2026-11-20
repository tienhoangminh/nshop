using nShop.Catalog.Client.Abstractions.Dtos;

namespace nShop.Catalog.Api.AutoMapperProfiles;

public class CatalogReadModel2GrpcProfile : Profile
{
    public CatalogReadModel2GrpcProfile()
    {
        CreateMap<CategoryDto, GrpcCategory>()
            .ConvertUsing(source => new GrpcCategory
            {
                Id = source.Id.ToString(),
                TenantId = source.TenantId.ToString(),
                ParentId = source.ParentId.HasValue ? source.ParentId.Value.ToString() : string.Empty,
                Name = source.Name,
                Slug = source.Slug
            });

        CreateMap<ProductVariantValueDto, GrpcDimensionValue>()
            .ConvertUsing(source => new GrpcDimensionValue
            {
                Name = source.Name,
                Value = source.Value
            });

        CreateMap<ProductVariantDto, GrpcVariant>()
            .ConvertUsing((source, _, context) =>
            {
                var variant = new GrpcVariant
                {
                    Id = source.Id.ToString(),
                    ProductId = source.ProductId.ToString(),
                    Name = source.Name,
                    Sku = source.Sku,
                    IsDefault = source.IsDefault,
                    Price = source.Price,
                    DiscountPrice = source.DiscountPrice
                };
                variant.DimensionValues.AddRange(
                    source.DimensionValues.Select(context.Mapper.Map<GrpcDimensionValue>));
                return variant;
            });

        CreateMap<VariationDimensionDto, GrpcVariationDimension>()
            .ConvertUsing((source, _, _) => new GrpcVariationDimension
            {
                Name = source.Name,
                DisplayName = source.DisplayName,
                DisplayPosition = string.Empty,
                DisplayStyle = source.DisplayStyle switch
                {
                    DomainEvents.VariationDisplayStyles.Text => GrpcVariationDimensionDisplayStyles.Text,
                    DomainEvents.VariationDisplayStyles.Color => GrpcVariationDimensionDisplayStyles.Color,
                    _ => throw new InvalidOperationException(
                        $"Unsupported variation display style: {source.DisplayStyle}")
                },
                Values = { source.Values }
            });

        CreateMap<ProductDto, GrpcProduct>()
            .ConvertUsing((source, _, context) =>
            {
                var product = new GrpcProduct
                {
                    Id = source.Id.ToString(),
                    CategoryId = source.CategoryId.ToString(),
                    Name = source.Name,
                    Description = source.Description,
                    Slug = source.Slug,
                    TenantId = source.TenantId.ToString()
                };
                product.Tags.AddRange(source.Tags);
                product.Images.AddRange(source.Images);
                product.Groups.AddRange(source.Groups.Select(group => group.ToString()));
                product.VariationDimensions.AddRange(
                    source.VariationDimensions.Select(context.Mapper.Map<GrpcVariationDimension>));
                product.Variants.AddRange(
                    source.Variants.Select(context.Mapper.Map<GrpcVariant>));
                return product;
            });
    }
}
