namespace nShop.Catalog.Api.Handlers.Commands;

public class UnpublishProductCommandHandler(
    IValidator<UnpublishProductCommand> validator,
    IEventRepository eventStore) : IRequestHandler<UnpublishProductCommand, Result>
{
    private readonly IValidator<UnpublishProductCommand> validator =
        validator ?? throw new ArgumentNullException(nameof(validator));

    private readonly IEventRepository eventStore = eventStore ?? throw new ArgumentNullException(nameof(eventStore));


    public async Task<Result> Handle(UnpublishProductCommand command, CancellationToken cancellationToken)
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

        product.Unpublish();

        await eventStore.UpdateAsync(product.ProductId, product, cancellationToken: cancellationToken);

        product.ResetEvents();

        return Result.Success();
    }
}

public class UnpublishProductCommand : IRequest<Result>
{
    public Guid ProductId { get; set; }
}

public class UnpublishProductCommandValidator : AbstractValidator<UnpublishProductCommand>
{
    public UnpublishProductCommandValidator()
    {
        RuleFor(x => x.ProductId).NotEmpty();
    }
}
