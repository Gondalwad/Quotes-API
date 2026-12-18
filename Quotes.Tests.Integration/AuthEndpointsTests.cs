using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Quotes.Tests.Integration.Infrastructure;

namespace Quotes.Tests.Integration;

[Collection(SqlServerCollection.Name)]
public class AuthEndpointsTests : IntegrationTestBase
{
    public AuthEndpointsTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    private const string Email = "user@example.com";
    private const string Password = "P@ssw0rd!";

    private async Task<(string Access, string Refresh)> LoginAsync()
    {
        var response = await Client.PostAsJsonAsync(
            "/api/auth/login", new { email = Email, password = Password });

        response.EnsureSuccessStatusCode();
        var body = await ReadJsonAsync(response);

        return (body.GetProperty("access_token").GetString()!,
                body.GetProperty("refresh_token").GetString()!);
    }

    private Task<HttpResponseMessage> RefreshAsync(string refreshToken) =>
        Client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken });

    // ---------- POST /api/auth/login ----------

    [Fact]
    public async Task Login_ValidCredentials_ReturnsTokens()
    {
        await SeedUserAsync(Email, Password);

        var response = await Client.PostAsJsonAsync(
            "/api/auth/login", new { email = Email, password = Password });
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(string.IsNullOrEmpty(body.GetProperty("access_token").GetString()));
        Assert.False(string.IsNullOrEmpty(body.GetProperty("refresh_token").GetString()));
        Assert.Equal(15 * 60, body.GetProperty("expires_in").GetInt32());

        var storedTokens = await WithDbAsync(db => db.RefreshTokens.CountAsync());
        Assert.Equal(1, storedTokens);
    }

    [Fact]
    public async Task Login_WrongPassword_Returns401()
    {
        await SeedUserAsync(Email, Password);

        var response = await Client.PostAsJsonAsync(
            "/api/auth/login", new { email = Email, password = "wrong" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_UnknownUser_Returns401()
    {
        var response = await Client.PostAsJsonAsync(
            "/api/auth/login", new { email = "nobody@example.com", password = Password });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_MissingFields_Returns400()
    {
        var response = await Client.PostAsJsonAsync(
            "/api/auth/login", new { email = "", password = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Login_IssuedAccessToken_IsAcceptedByProtectedEndpoint()
    {
        await SeedUserAsync(Email, Password);
        var (access, _) = await LoginAsync();
        Authorize(access);

        var response = await Client.PostAsJsonAsync(
            "/api/quotes", new { author = "Ada Lovelace", text = "Imagination is the discovering faculty." });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // ---------- POST /api/auth/refresh ----------

    [Fact]
    public async Task Refresh_ValidToken_RotatesToNewToken()
    {
        await SeedUserAsync(Email, Password);
        var (_, refresh) = await LoginAsync();

        var response = await RefreshAsync(refresh);
        var body = await ReadJsonAsync(response);
        var newRefresh = body.GetProperty("refresh_token").GetString();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(string.IsNullOrEmpty(body.GetProperty("access_token").GetString()));
        Assert.NotEqual(refresh, newRefresh);
    }

    [Fact]
    public async Task Refresh_ReusedToken_Returns401AndRevokesWholeFamily()
    {
        await SeedUserAsync(Email, Password);

        // Login must succeed with exactly 200 OK and return a refresh token
        // (assertions carried over from the legacy QuotesApi.Tests suite).
        var login = await Client.PostAsJsonAsync(
            "/api/auth/login", new { email = Email, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        var original = (await ReadJsonAsync(login))
            .GetProperty("refresh_token").GetString();
        Assert.False(string.IsNullOrEmpty(original));

        var rotation = await RefreshAsync(original!);
        Assert.Equal(HttpStatusCode.OK, rotation.StatusCode);

        var rotated = (await ReadJsonAsync(rotation))
            .GetProperty("refresh_token").GetString();
        Assert.False(string.IsNullOrEmpty(rotated));
        Assert.NotEqual(original, rotated);

        var replay = await RefreshAsync(original!);
        var afterReplay = await RefreshAsync(rotated!);

        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, afterReplay.StatusCode);
    }

    [Fact]
    public async Task Refresh_AfterExpiry_Returns401()
    {
        await SeedUserAsync(Email, Password);
        var (_, refresh) = await LoginAsync();

        // Refresh tokens live 7 days; move the fake clock past that.
        Clock.Advance(TimeSpan.FromDays(8));

        var response = await RefreshAsync(refresh);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Refresh_UnknownToken_Returns401()
    {
        var response = await RefreshAsync("not-a-real-token");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Refresh_MissingToken_Returns400()
    {
        var response = await RefreshAsync("");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---------- POST /api/auth/logout ----------

    [Fact]
    public async Task Logout_RevokesRefreshToken_UsingFakeClockTime()
    {
        await SeedUserAsync(Email, Password);
        var (_, refresh) = await LoginAsync();
        var logoutTime = Clock.UtcNow.UtcDateTime;

        var logout = await Client.PostAsJsonAsync(
            "/api/auth/logout", new { refreshToken = refresh });
        var refreshAfterLogout = await RefreshAsync(refresh);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refreshAfterLogout.StatusCode);

        var revokedAt = await WithDbAsync(db =>
            db.RefreshTokens.Select(t => t.RevokedAt).SingleAsync());
        Assert.Equal(logoutTime, revokedAt);
    }

    [Fact]
    public async Task Logout_MissingToken_Returns400()
    {
        var response = await Client.PostAsJsonAsync(
            "/api/auth/logout", new { refreshToken = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
