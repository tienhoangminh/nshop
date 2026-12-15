using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using nShop.Inventory.Api;
using OpenTelemetry.Metrics;
using nShop.Inventory.Application;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Api.Authorization;
using nShop.Inventory.Api.Tenancy;
using nShop.Inventory.Infrastructure;
using nShop.Inventory.Infrastructure.Publishing;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

var authority = builder.Configuration["Authentication:Authority"];
var audience = builder.Configuration["Authentication:Audience"];
var isDevelopment = builder.Environment.IsDevelopment();

if (!isDevelopment && string.IsNullOrWhiteSpace(authority))
{
    throw new InvalidOperationException("Authentication:Authority must be configured outside Development.");
}

if (!isDevelopment && string.IsNullOrWhiteSpace(audience))
{
    throw new InvalidOperationException("Authentication:Audience must be configured outside Development.");
}

if (!string.IsNullOrWhiteSpace(authority) &&
    (!Uri.TryCreate(authority, UriKind.Absolute, out var authorityUri) ||
     authorityUri.Scheme != Uri.UriSchemeHttps))
{
    throw new InvalidOperationException("Authentication:Authority must be an absolute HTTPS URL.");
}

builder.Services.AddApplication();
builder.Services.AddInventoryAuthorization(builder.Environment);
builder.Services.AddGrpc();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Authority = authority;
        options.Audience = audience;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidAudience = audience,
            ClockSkew = TimeSpan.FromMinutes(5)
        };
    });
builder.Services.AddAuthorization();
builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics => metrics.AddMeter(OutboxMetrics.MeterName));
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IInventoryTenantContext, HttpInventoryTenantContext>();
builder.Services.AddScoped<IInventoryActorContext, HttpInventoryActorContext>();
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
