using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using nShop.Catalog.Aggregates;
using nShop.Catalog.Api;
using nShop.Catalog.Api.Bootstrapping;
using nShop.Catalog.Api.Handlers.Commands;
using nShop.Catalog.Api.Handlers.Queries;
using nShop.Catalog.Client.Abstractions.Dtos;
using nShop.Catalog.ReadModels.MongoDb;
using nShop.Catalog.SyncService.Abstractions;
using nShop.Core.SeedWork;
using nShop.Core.SeedWork.Results;

namespace nShop.Catalog.IntegrationTests.DependencyInjection;

public class CatalogDependencyRegistrationTests
{
    [Fact]
    public void Production_registration_resolves_CatalogApi_and_external_clients()
    {
        using var services = CreateServiceProvider();

        Assert.IsType<CatalogApi>(services.GetRequiredService<CatalogApi>());
        Assert.IsType<MongoDbReadModelSyncDataReader<ProductDto>>(
            services.GetRequiredService<IReadModelSyncDataReader<ProductDto>>());
        Assert.IsType<MongoDbReadModelSyncDataReader<CategoryDto>>(
            services.GetRequiredService<IReadModelSyncDataReader<CategoryDto>>());
        Assert.NotNull(services.GetRequiredService<Elastic.Clients.Elasticsearch.ElasticsearchClient>());
    }

    [Fact]
    public void Production_registration_resolves_every_command_and_query_handler()
    {
        using var services = CreateServiceProvider();
        var handlerContracts = new[] { typeof(CatalogApi).Assembly, typeof(Product).Assembly }
            .SelectMany(assembly => assembly.DefinedTypes)
            .Where(type => type.IsClass && !type.IsAbstract)
            .SelectMany(type => type.ImplementedInterfaces)
            .Where(contract => contract.IsGenericType
                               && contract.GetGenericTypeDefinition() == typeof(IRequestHandler<,>))
            .Distinct()
            .ToArray();

        Assert.Equal(14, handlerContracts.Length);
        foreach (var contract in handlerContracts)
        {
            Assert.NotNull(services.GetRequiredService(contract));
        }
    }

    [Fact]
    public void Production_registration_registers_existing_validators_and_resolves_handlers_without_missing_validators()
    {
        using var services = CreateServiceProvider();
        var validatorContracts = typeof(CatalogApi).Assembly.DefinedTypes
            .Where(type => type.IsClass && !type.IsAbstract)
            .SelectMany(type => type.ImplementedInterfaces)
            .Where(contract => contract.IsGenericType
                               && contract.GetGenericTypeDefinition() == typeof(IValidator<>))
            .Distinct()
            .ToArray();

        Assert.Equal(9, validatorContracts.Length);
        foreach (var contract in validatorContracts)
        {
            Assert.NotNull(services.GetRequiredService(contract));
        }

        Assert.Null(services.GetService(typeof(IValidator<CreateProductCommand>)));
        Assert.Null(services.GetService(typeof(IValidator<UpdateProductCommand>)));
        Assert.Null(services.GetService(typeof(IValidator<UpdateCategoryCommand>)));
        Assert.Null(services.GetService(typeof(IValidator<FindCategoryByIdRequest>)));

        Assert.NotNull(services.GetRequiredService<IRequestHandler<CreateProductCommand, Result<CreateProductResponse>>>());
        Assert.NotNull(services.GetRequiredService<IRequestHandler<UpdateProductCommand, Result>>());
        Assert.NotNull(services.GetRequiredService<IRequestHandler<UpdateCategoryCommand, Result<UpdateCategoryResponse>>>());
        Assert.NotNull(services.GetRequiredService<IRequestHandler<FindCategoryByIdRequest, Result<FindCategoryByIdResponse>>>());
    }

    private static ServiceProvider CreateServiceProvider()
    {
        var builder = WebApplication.CreateBuilder();
        builder.AddServiceDefaults();
        builder.Configuration["ConnectionStrings:catalog-mongo-db"] = "mongodb://127.0.0.1:27017";
        builder.Configuration["ConnectionStrings:elasticsearch"] = "http://127.0.0.1:9200";
        builder.Configuration["ConnectionStrings:event-bus"] = "127.0.0.1:9092";
        builder.Configuration["ConnectionStrings:eventstore"] = "esdb://127.0.0.1:2113?tls=false";
        builder.RegisterServices();
        builder.Services.AddSingleton<IEventRepository, UnusedEventRepository>();

        return builder.Services.BuildServiceProvider();
    }

    private sealed class UnusedEventRepository : IEventRepository
    {
        public Task<T?> FindAsync<T>(Guid id, ulong? version = null, CancellationToken cancellationToken = default)
            where T : class, IAggregate => throw new NotSupportedException();

        public Task<ulong> AddAsync<T>(Guid id, T aggregate, CancellationToken cancellationToken = default)
            where T : class, IAggregate => throw new NotSupportedException();

        public Task<ulong> UpdateAsync<T>(
            Guid id,
            T aggregate,
            ulong? expectedRevision = null,
            CancellationToken cancellationToken = default)
            where T : class, IAggregate => throw new NotSupportedException();

        public Task<ulong> DeleteAsync<T>(
            Guid id,
            T aggregate,
            ulong? expectedRevision = null,
            CancellationToken cancellationToken = default)
            where T : class, IAggregate => throw new NotSupportedException();
    }
}
