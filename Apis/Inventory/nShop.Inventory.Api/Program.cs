using OpenTelemetry.Metrics;
using nShop.Inventory.Application;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Api.Tenancy;
using nShop.Inventory.Infrastructure;
using nShop.Inventory.Infrastructure.Publishing;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddApplication();
builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics => metrics.AddMeter(OutboxMetrics.MeterName));
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IInventoryTenantContext, HttpInventoryTenantContext>();
builder.Services.AddInfrastructure(builder.Configuration);

var app = builder.Build();

app.MapDefaultEndpoints();
app.MapGet("/", () => "Inventory service is running.");

app.Run();

public partial class Program
{
}
