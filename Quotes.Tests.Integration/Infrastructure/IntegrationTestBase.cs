using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using QuotesApi.Data;
using QuotesApi.Extensions;
using QuotesApi.Models;
using QuotesApi.Services;

namespace Quotes.Tests.Integration.Infrastructure;

/// <summary>
/// xUnit creates a new test-class instance per test, and InitializeAsync
/// runs per instance. So every single test gets:
///   - its own factory, pointed at its own new SQL Server database
///     (created + migrated on startup, dropped afterwards)
///   - its own HttpClient
///   - its own FakeClock
/// The SQL Server container itself is shared via SqlServerContainerFixture.
/// Derived classes must be marked [Collection(SqlServerCollection.Name)].
/// </summary>
public abstract class IntegrationTestBase : IAsyncLifetime
{
    private readonly SqlServerContainerFixture _sqlServer;

    protected IntegrationTestBase(SqlServerContainerFixture sqlServer)
    {
        _sqlServer = sqlServer;
    }

    protected QuotesApiFactory Factory { get; private set; } = null!;

    protected HttpClient Client { get; private set; } = null!;

    protected FakeClock Clock => Factory.Clock;

    public Task InitializeAsync()
    {
        Factory = new QuotesApiFactory(
            _sqlServer.CreateDatabaseConnectionString());

        // CreateClient boots the host -> Program.cs runs MigrateAsync.
        Client = Factory.CreateClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        Client.Dispose();
        await Factory.DropDatabaseAsync();
        await Factory.DisposeAsync();
    }

    // ---------- tokens ----------

    protected string CreateToken(
        string scope,
        string subject = "1",
        bool expired = false,
        string? signingKey = null)
    {
        var key = new SymmetricSecurityKey(
            Convert.FromBase64String(signingKey ?? Factory.JwtKey));

        var claims = new[]
        {
            new Claim("sub", subject),
            new Claim("scope", scope),
            new Claim("jti", Guid.NewGuid().ToString())
        };

        var now = DateTime.UtcNow;

        var token = new JwtSecurityToken(
            issuer: QuotesApiFactory.Issuer,
            audience: QuotesApiFactory.Audience,
            claims: claims,
            notBefore: expired ? now.AddMinutes(-30) : now.AddMinutes(-1),
            expires: expired ? now.AddMinutes(-5) : now.AddMinutes(15),
            signingCredentials: new SigningCredentials(
                key, SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>
    /// Creates a token shaped like an Entra access token ("scp" claim).
    /// By default it is signed with the factory's stand-in Entra key and
    /// comes from the configured directory ("tid").
    /// </summary>
    protected string CreateEntraToken(
        string scp,
        string subject = "entra-user",
        string? issuer = null,
        string? signingKey = null,
        string? tenantId = null)
    {
        var key = new SymmetricSecurityKey(
            Convert.FromBase64String(signingKey ?? Factory.EntraSigningKey));

        var claims = new List<Claim>
        {
            new("sub", subject),
            new("scp", scp)
        };
        // Another issuer gets no "tid" unless the test asks for one.
        tenantId ??= issuer is null ? Guid.Empty.ToString() : null;
        if (tenantId is not null)
            claims.Add(new Claim("tid", tenantId));

        var now = DateTime.UtcNow;

        var token = new JwtSecurityToken(
            issuer: issuer ?? QuotesApiFactory.EntraIssuer,
            audience: QuotesApiFactory.EntraAudience,
            claims: claims,
            notBefore: now.AddMinutes(-1),
            expires: now.AddMinutes(15),
            signingCredentials: new SigningCredentials(
                key, SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    // Shaped like a managed identity token: "roles", and no "scp".
    protected string CreateGatewayToken(
        string? role = "Gateway.Invoke",
        string? audience = null,
        string? signingKey = null,
        bool expired = false,
        string? issuer = null)
    {
        var claims = new List<Claim> { new("sub", "gateway-identity") };
        if (role is not null)
            claims.Add(new Claim("roles", role));

        var now = DateTime.UtcNow;
        var key = new SymmetricSecurityKey(
            Convert.FromBase64String(signingKey ?? Factory.EntraSigningKey));

        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: issuer ?? QuotesApiFactory.EntraIssuer,
            audience: audience ?? QuotesApiFactory.EntraAudience,
            claims: claims,
            notBefore: now.AddMinutes(-30),
            expires: expired ? now.AddMinutes(-5) : now.AddMinutes(15),
            signingCredentials: new SigningCredentials(
                key, SecurityAlgorithms.HmacSha256)));
    }

    protected HttpClient CreateAuthorizedClient(
        string scope, string subject = "1")
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue(
                "Bearer", CreateToken(scope, subject));
        return client;
    }

    protected void Authorize(string accessToken) =>
        Client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", accessToken);

    // ---------- data helpers ----------

    protected async Task<int> SeedUserAsync(
        string email = "user@example.com",
        string password = "P@ssw0rd!")
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();

        var user = new User
        {
            Email = email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(password)
        };

        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    protected async Task<T> WithDbAsync<T>(
        Func<QuotesDbContext, Task<T>> action)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        return await action(db);
    }

    /// <summary>Creates a quote through the API, owned by <paramref name="subject"/>.</summary>
    protected async Task<int> CreateQuoteViaApiAsync(
        string author = "Steve Jobs",
        string text = "Stay hungry, stay foolish.",
        string subject = "1")
    {
        using var client = CreateAuthorizedClient("quotes.write", subject);

        var response = await client.PostAsJsonAsync(
            "/api/quotes", new { author, text });

        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("id").GetInt32();
    }

    /// <summary>The Set-Cookie header for the refresh token.</summary>
    protected static string RefreshCookieHeader(HttpResponseMessage response) =>
        Assert.Single(response.Headers.GetValues("Set-Cookie"),
            c => c.StartsWith(RefreshTokenCookie.Name + "="));

    /// <summary>The refresh token that a response stores in its cookie.</summary>
    protected static string ReadRefreshToken(HttpResponseMessage response) =>
        Uri.UnescapeDataString(
            RefreshCookieHeader(response).Split(';')[0].Split('=', 2)[1]);

    /// <summary>
    /// Posts to refresh or logout as the UI does. The test client does not
    /// keep Secure cookies over http, so the cookie is added by hand.
    /// </summary>
    protected static async Task<HttpResponseMessage> PostWithRefreshCookieAsync(
        HttpClient client, string action, string? refreshToken, bool clientHeader = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/auth/{action}");

        if (refreshToken is not null)
            request.Headers.Add("Cookie", $"{RefreshTokenCookie.Name}={Uri.EscapeDataString(refreshToken)}");
        if (clientHeader)
            request.Headers.Add(ClientHeaderFilter.HeaderName, "QuoteUI");

        return await client.SendAsync(request);
    }

    protected static async Task<JsonElement> ReadJsonAsync(
        HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();
}
