using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Quotes.Tests.Integration.Infrastructure;

namespace Quotes.Tests.Integration;

/// <summary>
/// Rate limits on the sign-in endpoints, through the real pipeline and with
/// a limit of 2. Unknown emails are used, so allowed logins return 401.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class RateLimitTests : IntegrationTestBase
{
    public RateLimitTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    private const HttpStatusCode Allowed = HttpStatusCode.Unauthorized;
    private const HttpStatusCode Limited = HttpStatusCode.TooManyRequests;

    // One host per test, so every request in a test shares its counters.
    private HttpClient CreateLimitedClient() =>
        Factory.WithWebHostBuilder(b =>
        {
            foreach (var rule in new[] { "Login", "Register", "Refresh" })
            {
                b.UseSetting($"RateLimiting:{rule}:PermitLimit", "2");
                // Long enough that a slow test never reaches the next window.
                b.UseSetting($"RateLimiting:{rule}:Window", "01:00:00");
            }
        }).CreateClient();

    private static async Task<HttpResponseMessage> PostAsync(
        HttpClient client, string action, object body,
        params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/auth/{action}")
        {
            Content = JsonContent.Create(body)
        };
        foreach (var (name, value) in headers)
            request.Headers.Add(name, value);

        return await client.SendAsync(request);
    }

    // A different email every time: only the address is counted.
    private static async Task<HttpStatusCode> LoginAsync(
        HttpClient client, params (string Name, string Value)[] headers) =>
        (await PostAsync(client, "login",
            new { email = $"{Guid.NewGuid():N}@example.com", password = "P@ssw0rd!" },
            headers)).StatusCode;

    private (string, string)[] ViaGateway(string clientIp) =>
    [
        ("X-Gateway-Authorization", $"Bearer {CreateGatewayToken()}"),
        ("X-Gateway-Client-IP", clientIp)
    ];

    [Theory]
    [InlineData("login")]
    [InlineData("register")]
    [InlineData("refresh")]
    public async Task OverTheLimit_Returns429ProblemDetails_WithRetryAfter(string action)
    {
        using var client = CreateLimitedClient();

        // Refused (nothing useful was sent), but the attempts still count.
        for (var i = 0; i < 2; i++)
            Assert.NotEqual(Limited, (await PostAsync(client, action, new { })).StatusCode);

        var response = await PostAsync(client, action, new { });

        Assert.Equal(Limited, response.StatusCode);
        Assert.InRange(response.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 3600);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(429, (await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Status);
    }

    [Fact]
    public async Task LimitedLogin_DoesNotAffectOtherEndpoints()
    {
        using var client = CreateLimitedClient();
        for (var i = 0; i < 3; i++)
            await LoginAsync(client);

        Assert.Equal(Limited, await LoginAsync(client));
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await PostWithRefreshCookieAsync(client, "refresh", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/quotes")).StatusCode);
    }

    [Fact]
    public async Task AttackerCannotLockOutAnotherUser()
    {
        await SeedUserAsync("victim@example.com", "P@ssw0rd!");
        using var client = CreateLimitedClient();

        // Someone else keeps trying wrong passwords for the victim's email.
        for (var i = 0; i < 4; i++)
        {
            await PostAsync(client, "login",
                new { email = "victim@example.com", password = "Wrong-one" },
                ViaGateway("203.0.113.1"));
        }

        var victim = await PostAsync(client, "login",
            new { email = "victim@example.com", password = "P@ssw0rd!" },
            ViaGateway("203.0.113.2"));

        Assert.Equal(HttpStatusCode.OK, victim.StatusCode);
    }

    [Fact]
    public async Task ViaGateway_EachClientAddressHasItsOwnLimit()
    {
        using var client = CreateLimitedClient();
        var first = ViaGateway("203.0.113.1");

        Assert.Equal(Allowed, await LoginAsync(client, first));
        Assert.Equal(Allowed, await LoginAsync(client, first));
        Assert.Equal(Limited, await LoginAsync(client, first));
        Assert.Equal(Allowed, await LoginAsync(client, ViaGateway("203.0.113.2")));
    }

    [Fact]
    public async Task ClientIpHeader_WithoutAValidGatewayToken_IsIgnored()
    {
        using var client = CreateLimitedClient();

        // A new address each time, but no proof of being the gateway.
        Assert.Equal(Allowed, await LoginAsync(client, ("X-Gateway-Client-IP", "203.0.113.1")));
        Assert.Equal(Allowed, await LoginAsync(client,
            ("X-Gateway-Client-IP", "203.0.113.2"), ("X-Gateway-Authorization", "Bearer forged")));
        Assert.Equal(Limited, await LoginAsync(client, ("X-Gateway-Client-IP", "203.0.113.3")));
    }

    [Fact]
    public async Task ForwardedFor_OnlyTheLastAddressCounts()
    {
        using var client = CreateLimitedClient();

        // The caller invents the first address; Azure appends the last one.
        Assert.Equal(Allowed, await LoginAsync(client, ("X-Forwarded-For", "10.0.0.1, 198.51.100.7")));
        Assert.Equal(Allowed, await LoginAsync(client, ("X-Forwarded-For", "10.0.0.2, 198.51.100.7")));
        Assert.Equal(Limited, await LoginAsync(client, ("X-Forwarded-For", "10.0.0.3, 198.51.100.7")));
        Assert.Equal(Allowed, await LoginAsync(client, ("X-Forwarded-For", "10.0.0.3, 198.51.100.8")));
    }
}
