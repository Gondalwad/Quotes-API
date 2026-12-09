using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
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
///   1. QuotesDbContext -> a private in-memory SQLite database
///   2. IClock          -> FakeClock
/// Everything else (auth, policies, middleware, endpoints, migrations)
/// is the production pipeline.
///
/// One factory == one database. Tests create a new factory per test,
/// so no state is ever shared.
/// </summary>
public sealed class QuotesApiFactory : WebApplicationFactory<Program>
{
    public const string Issuer = "QuotesApi";
    public const string Audience = "QuotesApi";

    // Random signing key per factory: tokens from one test can never
    // be valid in another.
    public string JwtKey { get; } =
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    public FakeClock Clock { get; } = new();

    // An in-memory SQLite database lives only as long as its connection
    // is open, so the factory owns and holds the connection.
    private readonly SqliteConnection _connection =
        new("DataSource=:memory:");

    public QuotesApiFactory()
    {
        _connection.Open();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureTestServices(services =>
        {
            // Replace the file-based SQLite registration with the
            // in-memory connection. Program.cs still runs MigrateAsync,
            // so the schema is built from the real EF migrations.
            services.RemoveAll<DbContextOptions<QuotesDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<QuotesDbContext>>();
            services.AddDbContext<QuotesDbContext>(options =>
                options.UseSqlite(_connection));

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
                ["ConnectionStrings:DefaultConnection"] = "DataSource=:memory:",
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

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing)
        {
            _connection.Dispose();
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
