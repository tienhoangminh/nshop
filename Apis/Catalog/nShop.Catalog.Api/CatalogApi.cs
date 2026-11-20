using Elastic.Clients.Elasticsearch;
using nShop.Catalog.Client.Abstractions.Dtos;
using nShop.Catalog.SyncService.Abstractions;
using nShop.Core.SeedWork.Results;

namespace nShop.Catalog.Api;

internal partial class CatalogApi : CatalogService.CatalogServiceBase
{
    private readonly ILogger<CatalogApi> logger;
    private readonly IReadModelSyncDataReader<ProductDto> productDtoReader;
    private readonly IReadModelSyncDataReader<CategoryDto> categoryDtoReader;
    private readonly ElasticsearchClient elasticsearchClient;
    private readonly IMediator mediator;
    private readonly IMapper mapper;

    public CatalogApi(
        IReadModelSyncDataReader<ProductDto> productDtoReader,
        IReadModelSyncDataReader<CategoryDto> categoryDtoReader,
        ElasticsearchClient elasticsearchClient,
        IMediator mediator, IMapper mapper, ILogger<CatalogApi> logger)
    {
        this.productDtoReader = productDtoReader;
        this.categoryDtoReader = categoryDtoReader;
        this.elasticsearchClient = elasticsearchClient;
        this.mediator = mediator;
        this.mapper = mapper;
        this.logger = logger;
    }

    private static Guid ParseGuid(string value, string fieldName)
    {
        if (!Guid.TryParse(value, out var id))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, $"Invalid {fieldName}"));
        }

        return id;
    }

    private static Guid? ParseOptionalGuid(string value, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return ParseGuid(value, fieldName);
    }

    private static Guid[] ParseGuids(IEnumerable<string> values, string fieldName)
    {
        var parsed = new List<Guid>();
        foreach (var value in values)
        {
            if (!Guid.TryParse(value, out var id))
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, $"Invalid {fieldName}"));
            }

            parsed.Add(id);
        }

        return [.. parsed];
    }

    private static RpcException CreateRpcException(ResultStatus resultStatus, IEnumerable<ResultError> errors)
    {
        var errorList = errors.ToArray();
        var statusCode = resultStatus switch
        {
            ResultStatus.NotFound => StatusCode.NotFound,
            ResultStatus.Invalid => StatusCode.InvalidArgument,
            _ when errorList.Any(error => error.ErrorCode == "Validation") => StatusCode.InvalidArgument,
            _ => StatusCode.Internal
        };
        var detail = string.Join(',', errorList.Select(error => error.ErrorMessage).Where(message => !string.IsNullOrWhiteSpace(message)));

        return new RpcException(new Status(
            statusCode,
            string.IsNullOrEmpty(detail) ? "Request could not be completed." : detail));
    }
}