using nShop.Core.SeedWork.Results;

namespace nShop.Catalog.Api.Handlers.Queries;

public class FindCategoryByIdQueryHandler : IRequestHandler<FindCategoryByIdRequest, Result<FindCategoryByIdResponse>>
{
    private readonly IEventRepository eventStore;
    private readonly IMapper mapper;

    public FindCategoryByIdQueryHandler(IEventRepository eventStore, IMapper mapper)
    {
        this.eventStore = eventStore ?? throw new ArgumentNullException(nameof(eventStore));
        this.mapper = mapper ?? throw new ArgumentNullException(nameof(mapper));
    }

    public async Task<Result<FindCategoryByIdResponse>> Handle(FindCategoryByIdRequest request,
        CancellationToken cancellationToken)
    {
        var category = await eventStore.FindAsync<Category>(request.CategoryId, cancellationToken: cancellationToken);
        if (category == null)
        {
            return Result<FindCategoryByIdResponse>.Failure(new ResultError("CategoryNotFound",
                $"Category with ID {request.CategoryId} not found."));
        }

        return Result<FindCategoryByIdResponse>.Success(mapper.Map<FindCategoryByIdResponse>(category));
    }
}

public class FindCategoryByIdRequest : IRequest<Result<FindCategoryByIdResponse>>
{
    public Guid CategoryId { get; set; }
}

public class FindCategoryByIdResponse
{
    public Guid CategoryId { get; set; }
    public Guid TenantId { get; set; }
    public Guid? ParentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
