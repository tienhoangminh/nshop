namespace nShop.Catalog.Api.Handlers.Commands;

public class PublishCategoryHandler : IRequestHandler<PublishCategoryCommand, Result>
{
    private readonly IValidator<PublishCategoryCommand> validator;
    private readonly IEventRepository eventStore;

    public PublishCategoryHandler(IValidator<PublishCategoryCommand> validator, IEventRepository eventStore)
    {
        this.validator = validator ?? throw new ArgumentNullException(nameof(validator));
        this.eventStore = eventStore ?? throw new ArgumentNullException(nameof(eventStore));
    }

    public async Task<Result> Handle(PublishCategoryCommand command, CancellationToken cancellationToken)
    {
        var validationResult = await validator.ValidateAsync(command, cancellationToken);
        if (!validationResult.IsValid)
        {
            return Result.Failure(validationResult.Errors.Select(e =>
                new Core.SeedWork.Results.ValidationError(e.PropertyName, e.ErrorMessage)));
        }

        var category =
            await eventStore.FindAsync<Category>(command.CategoryId, null, cancellationToken: cancellationToken);
        if (category == null)
        {
            return Result.NotFound();
        }

        category.Publish();

        await eventStore.UpdateAsync(category.CategoryId, category, cancellationToken: cancellationToken);

        category.ResetEvents();

        return Result.Success();
    }
}

public class PublishCategoryCommand : IRequest<Result>
{
    public Guid CategoryId { get; set; }
}

public class PublishCategoryCommandValidator : AbstractValidator<PublishCategoryCommand>
{
    public PublishCategoryCommandValidator()
    {
        RuleFor(x => x.CategoryId).NotEmpty();
    }
}