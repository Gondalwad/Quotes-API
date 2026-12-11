using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;
using System.Security.Cryptography;

public class QuotesApiFactory : WebApplicationFactory<Program>
{
    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(), $"quotes-{Guid.NewGuid()}.db");

    public static readonly string JwtKey =
        Convert.ToBase64String(
            RandomNumberGenerator.GetBytes(32));

    protected override void ConfigureWebHost(
        IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureHostConfiguration(config =>
        {
            config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] =
                        $"Data Source={_dbPath}",

                    ["Jwt:SigningKey"] = JwtKey,
                    ["Jwt:Issuer"] = "QuotesApi",
                    ["Jwt:Audience"] = "QuotesApi",
                    ["Jwt:AccessTokenLifetime"] = "00:15:00",
                    ["Jwt:RefreshTokenLifetime"] = "7.00:00:00",

                    ["Entra:TenantId"] = Guid.Empty.ToString(),
                    ["Entra:ClientId"] = Guid.Empty.ToString()
                });
        });

        return base.CreateHost(builder);
    }
}