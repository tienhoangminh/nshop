using Microsoft.AspNetCore.Authentication.JwtBearer;
using nShop.Inventory.Api;
using OpenTelemetry.Metrics;
using nShop.Inventory.Application;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Api.Tenancy;
using nShop.Inventory.Infrastructure;
using nShop.Inventory.Infrastructure.Publishing;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

var authority = builder.Configuration["Authentication:Authority"];
var audience = builder.Configuration["Authentication:Audience"];
if (!builder.Environment.IsDevelopment() &&
    (string.IsNullOrWhiteSpace(authority) || string.IsNullOrWhiteSpace(audience)))
{
    throw new InvalidOperationException(
        "Authentication:Authority and Authentication:Audience must be configured outside Development.");
}

if (!string.IsNullOrWhiteSpace(authority) &&
    (!Uri.TryCreate(authority, UriKind.Absolute, out var authorityUri) ||
     authorityUri.Scheme != Uri.UriSchemeHttps))
{
    throw new InvalidOperationException("Authentication:Authority must be an absolute HTTPS URL.");
}

builder.Services.AddApplication();
builder.Services.AddGrpc();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Authority = authority;
        options.Audience = audience;
    });
builder.Services.AddAuthorization();
builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics => metrics.AddMeter(OutboxMetrics.MeterName));
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IInventoryTenantContext, HttpInventoryTenantContext>();
builder.Services.AddInfrastructure(builder.Configuration);

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();
app.MapDefaultEndpoints();
app.MapGet("/", () => "Inventory service is running.");
app.MapGrpcService<InventoryGrpcService>().RequireAuthorization();

app.Run();

public partial class Program
{
}
