
namespace nShop.Catalog.Api.Handlers.Commands;

public class PublishProductCommandHandler(
    IValidator<PublishProductCommand> validator,
    IEventRepository eventStore) : IRequestHandler<PublishProductCommand, Result>
{
    private readonly IValidator<PublishProductCommand> validator =
        validator ?? throw new ArgumentNullException(nameof(validator));

    private readonly IEventRepository eventStore = eventStore ?? throw new ArgumentNullException(nameof(eventStore));

    public async Task<Result> Handle(PublishProductCommand command, CancellationToken cancellationToken)
    {
        var validationResult = await validator.ValidateAsync(command, cancellationToken);
        if (!validationResult.IsValid)
        {
            return Result.Failure(validationResult.Errors.Select(e =>
                new Core.SeedWork.Results.ValidationError(e.PropertyName, e.ErrorMessage)));
        }

        var product =
            await eventStore.FindAsync<Product>(command.ProductId, null, cancellationToken: cancellationToken);
        if (product == null)
        {
            return Result.NotFound();
        }

        product.Publish();

        await eventStore.UpdateAsync(product.ProductId, product, cancellationToken: cancellationToken);

        product.ResetEvents();

        return Result.Success();
    }
}

public class PublishProductCommand : IRequest<Result>
{
    public Guid ProductId { get; set; }
}

public class PublishProductCommandValidator : AbstractValidator<PublishProductCommand>
{
    public PublishProductCommandValidator()
    {
        RuleFor(x => x.ProductId).NotEmpty();
    }
}