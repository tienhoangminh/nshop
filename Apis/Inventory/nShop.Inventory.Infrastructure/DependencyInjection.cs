using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Infrastructure.Persistence;
using nShop.Inventory.Infrastructure.Persistence.Repositories;
using nShop.Inventory.Infrastructure.Publishing;
using nShop.Infrastructure.EventBus.Kafka;

namespace nShop.Inventory.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("inventory-db");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("Inventory database connection string is missing.");
        }

        services.AddDbContext<InventoryDbContext>(options => options.UseNpgsql(connectionString));
        services.AddScoped<IStockBalanceRepository, StockBalanceRepository>();
        services.AddScoped<IStockReservationRepository, StockReservationRepository>();
        services.AddScoped<IStockMovementRepository, StockMovementRepository>();
        services.AddScoped<IInventoryOperationRequestRepository, InventoryOperationRequestRepository>();
        services.AddScoped<OutboxMessageRepository>();
        services.AddScoped<IOutboxMessageRepository>(serviceProvider =>
            serviceProvider.GetRequiredService<OutboxMessageRepository>());
        services.AddScoped<IInventoryUnitOfWork>(serviceProvider =>
            serviceProvider.GetRequiredService<InventoryDbContext>());

        var kafkaConnectionString = configuration.GetConnectionString("event-bus");
        if (string.IsNullOrWhiteSpace(kafkaConnectionString))
        {
            throw new InvalidOperationException("Kafka event-bus connection string is missing.");
        }

        var topic = configuration["Inventory:Kafka:Topic"] ?? "inventory.events";
        services.AddSingleton<IProducer<string, string>>(_ =>
            new ProducerBuilder<string, string>(new ProducerConfig
            {
                BootstrapServers = kafkaConnectionString
            }).Build());
        services.AddKafkaEventBus(topic);
        services.AddScoped<OutboxPublisher>();
        services.AddHostedService<OutboxPublisherBackgroundService>();

        return services;
    }
}
