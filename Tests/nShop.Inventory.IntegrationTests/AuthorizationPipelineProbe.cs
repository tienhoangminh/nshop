using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Application.Commands;
using nShop.Inventory.Application.Handlers;
using nShop.Inventory.Application.Outcomes;
using nShop.Inventory.Domain;
using nShop.Inventory.Infrastructure.Persistence;

namespace nShop.Inventory.IntegrationTests;

public sealed class AuthorizationPipelineProbe
{
    private int _handlerInvocationCount;
    private int _beginTransactionCount;
    private int _saveChangesCount;

    public int HandlerInvocationCount => Volatile.Read(ref _handlerInvocationCount);
    public int BeginTransactionCount => Volatile.Read(ref _beginTransactionCount);
    public int SaveChangesCount => Volatile.Read(ref _saveChangesCount);
    public bool ThrowUnexpectedHandlerException { get; set; }

    internal void RecordHandlerInvocation() =>
        Interlocked.Increment(ref _handlerInvocationCount);

    internal void RecordBeginTransaction() =>
        Interlocked.Increment(ref _beginTransactionCount);

    internal void RecordSaveChanges() =>
        Interlocked.Increment(ref _saveChangesCount);
}

internal static class AuthorizationPipelineProbeRegistration
{
    public static IServiceCollection AddAuthorizationPipelineProbe(
        this IServiceCollection services,
        AuthorizationPipelineProbe probe)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(probe);

        services.AddSingleton(probe);

        services.RemoveAll<IInventoryUnitOfWork>();
        services.AddScoped<IInventoryUnitOfWork>(serviceProvider =>
            new CountingInventoryUnitOfWork(
                (IInventoryUnitOfWork)serviceProvider.GetRequiredService<InventoryDbContext>(),
                probe));

        services.RemoveAll<IRequestHandler<ReceiveStockCommand, InventoryResult<StockBalance>>>();
        services.AddScoped<IRequestHandler<ReceiveStockCommand, InventoryResult<StockBalance>>>(
            serviceProvider =>
                new CountingReceiveStockCommandHandler(
                    ActivatorUtilities.CreateInstance<ReceiveStockCommandHandler>(serviceProvider),
                    probe));

        return services;
    }

    private sealed class CountingInventoryUnitOfWork(
        IInventoryUnitOfWork inner,
        AuthorizationPipelineProbe probe) : IInventoryUnitOfWork
    {
        public Task SaveChangesAsync(CancellationToken cancellationToken)
        {
            probe.RecordSaveChanges();
            return inner.SaveChangesAsync(cancellationToken);
        }

        public Task<IInventoryTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
        {
            probe.RecordBeginTransaction();
            return inner.BeginTransactionAsync(cancellationToken);
        }
    }

    private sealed class CountingReceiveStockCommandHandler(
        ReceiveStockCommandHandler inner,
        AuthorizationPipelineProbe probe)
        : IRequestHandler<ReceiveStockCommand, InventoryResult<StockBalance>>
    {
        public Task<InventoryResult<StockBalance>> Handle(
            ReceiveStockCommand request,
            CancellationToken cancellationToken)
        {
            probe.RecordHandlerInvocation();

            if (probe.ThrowUnexpectedHandlerException)
            {
                throw new InvalidOperationException("sensitive handler failure");
            }

            return inner.Handle(request, cancellationToken);
        }
    }
}
