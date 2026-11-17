using nShop.Inventory.Application;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddApplication();

var app = builder.Build();

app.MapDefaultEndpoints();
app.MapGet("/", () => "Inventory service is running.");

app.Run();

public partial class Program
{
}
