using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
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
using QuotesApi.Emailer;
using QuotesApi.Extensions;
using QuotesApi.Messaging;

namespace Quotes.Tests.Integration.Infrastructure;

/// <summary>
/// Boots the real QuotesApi in-memory. Only four things are swapped:
///   1. QuotesDbContext -> a real SQL Server 2022 database
///                         (Testcontainers; one fresh database per factory)
///   2. IClock          -> FakeClock
///   3. IEmailSender    -> FakeEmailSender
///   4. The Service Bus publisher -> FakeUserRegisteredPublisher, unless
///                         the test supplies "ServiceBus" settings
/// Everything else (auth, policies, middleware, endpoints) is the
/// production pipeline. Program.cs runs MigrateAsync on startup, which
/// creates the database and applies the app's SQL Server migrations.
/// </summary>
public sealed class QuotesApiFactory : WebApplicationFactory<Program>
{
    public const string Issuer = "QuotesApi";
    public const string Audience = "QuotesApi";

    private readonly string _connectionString;
    private readonly IReadOnlyDictionary<string, string?>? _serviceBusSettings;

    public QuotesApiFactory(
        string connectionString,
        IReadOnlyDictionary<string, string?>? serviceBusSettings = null)
    {
        _serviceBusSettings = serviceBusSettings;
        _connectionString = connectionString;
    }

    // Random signing key per factory: tokens from one test can never
    // be valid in another.
    public string JwtKey { get; } =
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    public FakeClock Clock { get; } = new();

    public FakeEmailSender Emails { get; } = new();

    public FakeUserRegisteredPublisher Events { get; } = new();

    // Matches the Entra:TenantId / Entra:ClientId values configured below.
    public static readonly string EntraIssuer =
        $"https://login.microsoftonline.com/{Guid.Empty}/v2.0";

    public static readonly string EntraAudience = Guid.Empty.ToString();

    // Stands in for Entra's signing key: tokens signed with it are
    // "issued by Entra" as far as the app can tell.
    public string EntraSigningKey { get; } =
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureTestServices(services =>
        {
            // Replace the app's database registration so it can only ever
            // point at this test's Testcontainers database, whatever
            // connection string the environment or config might supply.
            // Migrations come from the app's own assembly (Migrations/).
            services.RemoveAll<DbContextOptions<QuotesDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<QuotesDbContext>>();
            services.AddDbContext<QuotesDbContext>(options =>
                options.UseQuotesSqlServer(_connectionString));

            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(Clock);

            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(Emails);

            if (_serviceBusSettings is null)
            {
                services.RemoveAll<IUserRegisteredPublisher>();
                services.AddSingleton<IUserRegisteredPublisher>(Events);
            }

            // Give the Entra scheme its signing keys directly instead of
            // fetching them from login.microsoftonline.com. The app's
            // validation rules (issuer, audience, lifetime) are unchanged.
            // The Gateway scheme trusts the same Entra tenant.
            foreach (var scheme in new[] { AuthSchemes.Entra, AuthSchemes.Gateway })
            services.Configure<JwtBearerOptions>(scheme, options =>
            {
                var configuration = new OpenIdConnectConfiguration
                {
                    Issuer = EntraIssuer
                };
                configuration.SigningKeys.Add(new SymmetricSecurityKey(
                    Convert.FromBase64String(EntraSigningKey)));

                options.Configuration = configuration;
            });
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        // Host configuration is visible while Program.cs builds its
        // services (JwtOptions is validated on startup).
        builder.ConfigureHostConfiguration(config =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = _connectionString,
                ["Jwt:SigningKey"] = JwtKey,
                ["Jwt:Issuer"] = Issuer,
                ["Jwt:Audience"] = Audience,
                ["Jwt:AccessTokenLifetime"] = "00:15:00",
                ["Jwt:RefreshTokenLifetime"] = "7.00:00:00",
                ["Entra:TenantId"] = Guid.Empty.ToString(),
                ["Entra:ClientId"] = Guid.Empty.ToString()
            });

            if (_serviceBusSettings is not null)
                config.AddInMemoryCollection(_serviceBusSettings);
        });

        return base.CreateHost(builder);
    }

    /// <summary>Drops this test's database so the container stays small.</summary>
    public async Task DropDatabaseAsync()
    {
        // SQL Server cannot drop a database that the relay is still using.
        await Services.GetRequiredService<OutboxRelay>().StopAsync(CancellationToken.None);

        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        await db.Database.EnsureDeletedAsync();
    }
}
