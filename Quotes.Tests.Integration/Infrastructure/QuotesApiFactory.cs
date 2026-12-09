using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using QuotesApi.Data;

namespace Quotes.Tests.Integration.Infrastructure;

/// <summary>
/// Boots the real QuotesApi in-memory. Only two things are swapped:
///   1. QuotesDbContext -> a real SQL Server 2022 database
///                         (Testcontainers; one fresh database per factory)
///   2. IClock          -> FakeClock
/// Everything else (auth, policies, middleware, endpoints) is the
/// production pipeline. Program.cs runs MigrateAsync on startup, which
/// creates the database and applies the SQL Server migrations.
/// </summary>
public sealed class QuotesApiFactory : WebApplicationFactory<Program>
{
    public const string Issuer = "QuotesApi";
    public const string Audience = "QuotesApi";

    private readonly string _connectionString;

    public QuotesApiFactory(string connectionString)
    {
        _connectionString = connectionString;
    }

    // Random signing key per factory: tokens from one test can never
    // be valid in another.
    public string JwtKey { get; } =
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    public FakeClock Clock { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureTestServices(services =>
        {
            // Replace the app's SQLite registration with SQL Server,
            // using the connection string from the Testcontainers container.
            services.RemoveAll<DbContextOptions<QuotesDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<QuotesDbContext>>();
            services.AddDbContext<QuotesDbContext>(options =>
                SqlServerOptions.Apply(options, _connectionString));

            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(Clock);
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        // Host configuration is visible while Program.cs builds its
        // services (AddInfrastructure reads Jwt:Key eagerly).
        builder.ConfigureHostConfiguration(config =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = _connectionString,
                ["Jwt:Key"] = JwtKey,
                ["Jwt:Issuer"] = Issuer,
                ["Jwt:Audience"] = Audience,
                ["Jwt:ExpiryMinutes"] = "15",
                ["Jwt:RefreshTokenExpiryDays"] = "7",
                ["Entra:TenantId"] = Guid.Empty.ToString(),
                ["Entra:ClientId"] = Guid.Empty.ToString()
            });
        });

        return base.CreateHost(builder);
    }

    /// <summary>Drops this test's database so the container stays small.</summary>
    public async Task DropDatabaseAsync()
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        await db.Database.EnsureDeletedAsync();
    }
}
