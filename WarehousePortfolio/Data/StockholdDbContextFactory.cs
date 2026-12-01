using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace WarehousePortfolio.Data;

public sealed class StockholdDbContextFactory : IDesignTimeDbContextFactory<StockholdDbContext>
{
    public StockholdDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("STOCKHOLD_CONNECTION")
            ?? "Host=localhost;Port=5432;Database=stockhold;Username=stockhold;Password=stockhold_local";

        var options = new DbContextOptionsBuilder<StockholdDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.SetPostgresVersion(16, 0))
            .Options;

        return new StockholdDbContext(options);
    }
}
