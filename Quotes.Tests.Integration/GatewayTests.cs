using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Quotes.Tests.Integration.Infrastructure;

namespace Quotes.Tests.Integration;

/// <summary>
/// Gateway:Required, checked through the real pipeline. Gateway tokens are
/// signed with the factory's stand-in Entra key.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class GatewayTests : IntegrationTestBase
{
    public GatewayTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    private const string Header = "X-Gateway-Authorization";

    private HttpClient CreateEnforcedClient(string? gatewayToken = null)
    {
        var client = Factory
            .WithWebHostBuilder(b => b.UseSetting("Gateway:Required", "true"))
            .CreateClient();

        if (gatewayToken is not null)
            client.DefaultRequestHeaders.Add(Header, $"Bearer {gatewayToken}");

        return client;
    }

    [Fact]
    public async Task NotRequiredByDefault_DirectRequestsWork()
    {
        var response = await Client.GetAsync("/api/quotes");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Required_OnlyAValidGatewayTokenIsAccepted()
    {
        var rejected = new Dictionary<string, string?>
        {
            ["missing"] = null,
            ["not a token"] = "forged",
            ["no role"] = CreateGatewayToken(role: null),
            ["wrong role"] = CreateGatewayToken(role: "Other.Role"),
            ["wrong audience"] = CreateGatewayToken(audience: "other-api"),
            ["wrong key"] = CreateGatewayToken(signingKey: Factory.JwtKey),
            ["expired"] = CreateGatewayToken(expired: true)
        };

        using var client = CreateEnforcedClient();

        foreach (var (name, token) in rejected)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/quotes");
            if (token is not null)
                request.Headers.Add(Header, $"Bearer {token}");

            var response = await client.SendAsync(request);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden,
                $"{name}: expected 403, got {(int)response.StatusCode}");
        }

        using var valid = new HttpRequestMessage(HttpMethod.Get, "/api/quotes");
        valid.Headers.Add(Header, $"Bearer {CreateGatewayToken()}");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(valid)).StatusCode);
    }

    [Fact]
    public async Task Required_GatewayTokenInAuthorizationHeader_IsNotAccepted()
    {
        using var client = CreateEnforcedClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateGatewayToken());

        var response = await client.GetAsync("/api/quotes");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Required_HealthStaysOpen()
    {
        using var client = CreateEnforcedClient();
        var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Required_GatewayTokenDoesNotReplaceTheUserToken()
    {
        var quote = new { author = "Ada", text = "Hello" };
        using var client = CreateEnforcedClient(CreateGatewayToken());

        var anonymous = await client.PostAsJsonAsync("/api/quotes", quote);

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateToken("quotes.write", "7"));
        var signedIn = await client.PostAsJsonAsync("/api/quotes", quote);
        var id = (await ReadJsonAsync(signedIn)).GetProperty("id").GetInt32();
        var stored = await WithDbAsync(db => db.Quotes.FindAsync(id).AsTask());

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Created, signedIn.StatusCode);
        Assert.Equal("7", stored!.OwnerId); // the user, not the gateway
    }
}
