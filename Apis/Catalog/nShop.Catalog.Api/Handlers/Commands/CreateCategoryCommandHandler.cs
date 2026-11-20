using nShop.Shared;

namespace nShop.Catalog.Api.Handlers.Commands;

public class CreateCategoryCommandHandler : IRequestHandler<CreateCategoryCommand, Result<CreateCategoryResponse>>
{
    private readonly IValidator<CreateCategoryCommand> validator;
    private readonly IEventRepository eventStore;

    public CreateCategoryCommandHandler(IValidator<CreateCategoryCommand> validator, IEventRepository eventStore)
    {
        this.validator = validator ?? throw new ArgumentNullException(nameof(validator));
        this.eventStore = eventStore ?? throw new ArgumentNullException(nameof(eventStore));
    }
    
    public async Task<Result<CreateCategoryResponse>> Handle(CreateCategoryCommand command, CancellationToken cancellationToken)
    {
        var validationResult = await validator.ValidateAsync(command, cancellationToken);
        if (!validationResult.IsValid)
        {
            return Result<CreateCategoryResponse>.Failure(validationResult.Errors.Select(e => new Core.SeedWork.Results.ResultError("Validation", e.PropertyName)));
        }
        
        var id = GuidHelpers.NewGuidVersion7();
        var category = Category.Create(id, command.TenantId, command.ParentId, command.Name, command.Slug);

        await eventStore.AddAsync(id, category, cancellationToken);

        category.ResetEvents();

        return Result<CreateCategoryResponse>.Success(new CreateCategoryResponse { Id = id });
    }
}

public class CreateCategoryCommand : IRequest<Result<CreateCategoryResponse>>, ITenancyEntity
{
    public Guid? ParentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public Guid TenantId { get; set; }

    public CreateCategoryCommand()
    {
    }

    public CreateCategoryCommand(Guid tenantId, Guid? parentId, string name, string slug)
    {
        TenantId = tenantId;
        ParentId = parentId;
        Name = name;
        Slug = slug;
    }
}

public class CreateCategoryResponse
{
    public Guid Id { get; set; }
}

public class CreateCategoryCommandValidator : AbstractValidator<CreateCategoryCommand>
{
    public CreateCategoryCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty();
    }
}