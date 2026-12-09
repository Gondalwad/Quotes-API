using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Models;
using System.Text.Json;

public class AuthenticationTests
    : IClassFixture<QuotesApiFactory>
{
    private readonly QuotesApiFactory _factory;
    private readonly HttpClient _client;

    public AuthenticationTests(QuotesApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private string GenerateToken(string scope, bool expired = false)
    {
        var key = new SymmetricSecurityKey(
            Convert.FromBase64String(QuotesApiFactory.JwtKey));

        var claims = new[]
        {
            new Claim("sub", "1"),
            new Claim("scope", scope),
            new Claim("jti", Guid.NewGuid().ToString())
        };

        var token = new JwtSecurityToken(
            issuer: "QuotesApi",
            audience: "QuotesApi",
            claims: claims,
            expires: expired
                ? DateTime.UtcNow.AddMinutes(-5)
                : DateTime.UtcNow.AddMinutes(15),
            signingCredentials: new SigningCredentials(
                key, SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    [Fact]
    public async Task AnonymousUser_Returns401()
    {
        var response = await _client.PostAsJsonAsync(
            "/api/quotes",
            new { author = "Steve Jobs", text = "Stay hungry" });

        Assert.Equal(HttpStatusCode.Unauthorized,
            response.StatusCode);
    }

    [Fact]
    public async Task WrongPolicy_Returns403()
    {
        _client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue(
                "Bearer", GenerateToken("quotes.read"));

        var response = await _client.PostAsJsonAsync(
            "/api/quotes",
            new { author = "Steve Jobs", text = "Stay hungry" });

        Assert.Equal(HttpStatusCode.Forbidden,
            response.StatusCode);
    }

    [Fact]
    public async Task CorrectPolicy_Returns201()
    {
        _client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue(
                "Bearer", GenerateToken("quotes.write"));

        var response = await _client.PostAsJsonAsync(
            "/api/quotes",
            new { author = "Steve Jobs", text = "Stay hungry" });

        Assert.Equal(HttpStatusCode.Created,
            response.StatusCode);
    }

    [Fact]
    public async Task ExpiredToken_Returns401()
    {
        _client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue(
                "Bearer", GenerateToken("quotes.write", true));

        var response = await _client.PostAsJsonAsync(
            "/api/quotes",
            new { author = "Steve Jobs", text = "Stay hungry" });

        Assert.Equal(HttpStatusCode.Unauthorized,
            response.StatusCode);
    }

    [Fact]
    public async Task RevokedRefreshChain_Returns401()
    {
        // Arrange: Create a test user
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider
                .GetRequiredService<QuotesDbContext>();

            db.Users.Add(new User
            {
                Email = "refresh-test@example.com",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword("1234")
            });

            await db.SaveChangesAsync();
        }

        // Login
        var loginResponse = await _client.PostAsJsonAsync(
            "/api/auth/login",
            new
            {
                email = "refresh-test@example.com",
                password = "1234"
            });

        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

        var loginData = await loginResponse.Content
            .ReadFromJsonAsync<JsonElement>();

        var oldToken = loginData
            .GetProperty("refresh_token").GetString();

        Assert.False(string.IsNullOrEmpty(oldToken));

        // Rotate refresh token
        var refreshResponse = await _client.PostAsJsonAsync(
            "/api/auth/refresh",
            new { refreshToken = oldToken });

        Assert.Equal(HttpStatusCode.OK, refreshResponse.StatusCode);

        var refreshData = await refreshResponse.Content
            .ReadFromJsonAsync<JsonElement>();

        var newToken = refreshData
            .GetProperty("refresh_token").GetString();

        Assert.False(string.IsNullOrEmpty(newToken));
        Assert.NotEqual(oldToken, newToken);

        // Replay the old refresh token
        var replayResponse = await _client.PostAsJsonAsync(
            "/api/auth/refresh",
            new { refreshToken = oldToken });

        Assert.Equal(HttpStatusCode.Unauthorized,
            replayResponse.StatusCode);

        // Verify the entire refresh chain is revoked
        var revokedResponse = await _client.PostAsJsonAsync(
            "/api/auth/refresh",
            new { refreshToken = newToken });

        Assert.Equal(HttpStatusCode.Unauthorized,
            revokedResponse.StatusCode);
    }
}