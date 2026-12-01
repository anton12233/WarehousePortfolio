using Microsoft.EntityFrameworkCore;
using WarehousePortfolio.Data;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers();
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

builder.Services.AddDbContext<StockholdDbContext>(options =>
{
    var connectionString = Environment.GetEnvironmentVariable("STOCKHOLD_CONNECTION")
                           ?? "Host=localhost;Port=5432;Database=stockhold;Username=stockhold;Password=stockhold_local";
    options.UseNpgsql(connectionString, npgsql => npgsql.SetPostgresVersion(16, 0));
});

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/openapi/v1.json", "WarehousePortfolio v1");
    });
}

app.UseHttpsRedirection();

app.UseAuthorization();

app.MapControllers();

app.Run();
