using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using QuotesApi.Data;

namespace Quotes.Tests.Integration.Infrastructure;

/// <summary>
/// Used only by `dotnet ef migrations add` to generate the SQL Server
/// migrations that live in this test project (SqlServerMigrations/).
/// The API's own migrations are SQLite-specific (TEXT keys,
/// Sqlite:Autoincrement) and cannot run against SQL Server.
///
/// Regenerate after a model change:
///   dotnet ef migrations add &lt;Name&gt; --project Quotes.Tests.Integration
///     --startup-project Quotes.Tests.Integration --output-dir SqlServerMigrations
/// </summary>
public sealed class SqlServerDesignTimeFactory
    : IDesignTimeDbContextFactory<QuotesDbContext>
{
    public QuotesDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<QuotesDbContext>();
        SqlServerOptions.Apply(
            options,
            "Server=localhost;Database=design_time;Trusted_Connection=True;TrustServerCertificate=True");

        return new QuotesDbContext(options.Options);
    }
}

public static class SqlServerOptions
{
    public static void Apply(
        DbContextOptionsBuilder options, string connectionString) =>
        options.UseSqlServer(connectionString, sql =>
            sql.MigrationsAssembly(
                typeof(SqlServerOptions).Assembly.GetName().Name));
}
