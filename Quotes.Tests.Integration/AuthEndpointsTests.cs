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
                ReadRefreshToken(response));
    }

    private Task<HttpResponseMessage> RefreshAsync(string? refreshToken) =>
        PostWithRefreshCookieAsync(Client, "refresh", refreshToken);

    private Task<HttpResponseMessage> LogoutAsync(string? refreshToken) =>
        PostWithRefreshCookieAsync(Client, "logout", refreshToken);

    private static void AssertCookieCleared(HttpResponseMessage response)
    {
        Assert.Equal("", ReadRefreshToken(response));
        Assert.Contains("max-age=0", RefreshCookieHeader(response));
    }

    // Past the time in which a replaced token still works.
    private void SkipGracePeriod() => Clock.Advance(TimeSpan.FromSeconds(31));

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
        Assert.Equal(15 * 60, body.GetProperty("expires_in").GetInt32());
        Assert.Equal(Email, body.GetProperty("email").GetString());

        // The refresh token is only in the cookie, where scripts can't read it.
        Assert.False(body.TryGetProperty("refresh_token", out _));
        Assert.NotEmpty(ReadRefreshToken(response));
        var attributes = RefreshCookieHeader(response).Split("; ").Skip(1).Order();
        Assert.Equal(
            new[] { "Partitioned", "httponly", "max-age=604800", "path=/api/auth", "samesite=none", "secure" }.Order(),
            attributes);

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

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(string.IsNullOrEmpty(body.GetProperty("access_token").GetString()));
        Assert.Equal(Email, body.GetProperty("email").GetString());
        Assert.False(body.TryGetProperty("refresh_token", out _));
        Assert.NotEqual(refresh, ReadRefreshToken(response));
    }

    [Fact]
    public async Task Refresh_ReusedToken_Returns401AndRevokesWholeFamily()
    {
        await SeedUserAsync(Email, Password);
        var (_, original) = await LoginAsync();
        var rotated = ReadRefreshToken(await RefreshAsync(original));
        SkipGracePeriod();

        var replay = await RefreshAsync(original);
        var afterReplay = await RefreshAsync(rotated);

        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, afterReplay.StatusCode);
        AssertCookieCleared(replay);
    }

    [Fact]
    public async Task Refresh_JustReplacedToken_StillWorks_AndKeepsBothTabsSignedIn()
    {
        await SeedUserAsync(Email, Password);
        var (_, original) = await LoginAsync();

        // Both tabs reloaded with the same cookie.
        var tabA = await RefreshAsync(original);
        var tabB = await RefreshAsync(original);

        Assert.Equal(HttpStatusCode.OK, tabB.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(ReadRefreshToken(tabA))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(ReadRefreshToken(tabB))).StatusCode);
    }

    [Fact]
    public async Task Refresh_JustReplacedToken_DoesNotWorkAfterLogout()
    {
        await SeedUserAsync(Email, Password);
        var (_, original) = await LoginAsync();
        var tabA = ReadRefreshToken(await RefreshAsync(original));
        var tabB = ReadRefreshToken(await RefreshAsync(original));

        await LogoutAsync(tabA);

        // Signing out ends every token of this login, within the grace period.
        foreach (var token in new[] { original, tabA, tabB })
            Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(token)).StatusCode);
    }

    [Theory]
    [InlineData("refresh")]
    [InlineData("logout")]
    public async Task CookieEndpoints_WithoutTheClientHeader_Return403_AndChangeNothing(string action)
    {
        await SeedUserAsync(Email, Password);
        var (_, refresh) = await LoginAsync();

        var response = await PostWithRefreshCookieAsync(Client, action, refresh, clientHeader: false);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(refresh)).StatusCode);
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
        AssertCookieCleared(response);
    }

    [Fact]
    public async Task Refresh_WithoutCookie_Returns401()
    {
        var response = await RefreshAsync(null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---------- POST /api/auth/logout ----------

    [Fact]
    public async Task Logout_RevokesRefreshToken_UsingFakeClockTime()
    {
        await SeedUserAsync(Email, Password);
        var (_, refresh) = await LoginAsync();
        var logoutTime = Clock.UtcNow.UtcDateTime;

        var logout = await LogoutAsync(refresh);
        var refreshAfterLogout = await RefreshAsync(refresh);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        AssertCookieCleared(logout);
        Assert.Equal(HttpStatusCode.Unauthorized, refreshAfterLogout.StatusCode);

        var revokedAt = await WithDbAsync(db =>
            db.RefreshTokens.Select(t => t.RevokedAt).SingleAsync());
        Assert.Equal(logoutTime, revokedAt);
    }

    [Fact]
    public async Task Logout_OnlyEndsThisLogin()
    {
        await SeedUserAsync(Email, Password);
        var (_, laptop) = await LoginAsync();
        var (_, phone) = await LoginAsync();

        await LogoutAsync(laptop);

        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(phone)).StatusCode);
    }

    [Fact]
    public async Task Logout_WithoutCookie_Returns204()
    {
        var response = await LogoutAsync(null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }
}
