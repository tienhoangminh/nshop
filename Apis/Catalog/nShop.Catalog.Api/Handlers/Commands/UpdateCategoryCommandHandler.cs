namespace nShop.Catalog.Api.Handlers.Commands;

public class UpdateCategoryCommandHandler : IRequestHandler<UpdateCategoryCommand, Result<UpdateCategoryResponse>>
{
    private readonly IEventRepository eventRepository;

    public UpdateCategoryCommandHandler(IEventRepository eventRepository)
    {
        this.eventRepository = eventRepository ?? throw new ArgumentNullException(nameof(eventRepository));
    }

    public async Task<Result<UpdateCategoryResponse>> Handle(UpdateCategoryCommand request, CancellationToken cancellationToken)
    {
        var category = await eventRepository.FindAsync<Category>(request.CategoryId, null, cancellationToken);
        if (category == null)
        {
            return Result<UpdateCategoryResponse>.NotFound();
        }

        category.Update(request.Name, request.Slug, request.ParentId);
        var result = await eventRepository.UpdateAsync(request.CategoryId, category, null, cancellationToken);

        category.ResetEvents();

        return Result<UpdateCategoryResponse>.Success(new UpdateCategoryResponse
        {
            Id = category.CategoryId,
            Name = category.Name,
            Slug = category.Slug,
            ParentId = category.ParentId,
            CreatedAt = category.CreatedAt,
            UpdatedAt = category.UpdatedAt
        });
    }
}

public class UpdateCategoryCommand : IRequest<Result<UpdateCategoryResponse>>, ITenancyEntity

{
    public Guid CategoryId { get; set; }
    public Guid? ParentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public Guid TenantId { get; set; }

    public UpdateCategoryCommand()
    {
    }

    public UpdateCategoryCommand(Guid categoryId, Guid? parentId, string name, string slug)
    {
        CategoryId = categoryId;
        ParentId = parentId;
        Name = name;
        Slug = slug;
    }
}

public class UpdateCategoryResponse
{
    public Guid Id { get; set; }
    public Guid? ParentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
