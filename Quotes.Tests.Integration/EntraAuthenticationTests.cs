using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Quotes.Tests.Integration.Infrastructure;

namespace Quotes.Tests.Integration;

/// <summary>
/// Tokens issued by Microsoft Entra. The Entra scheme validates them with
/// the factory's stand-in signing key; everything else is the real pipeline.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class EntraAuthenticationTests : IntegrationTestBase
{
    public EntraAuthenticationTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    private static readonly object ValidQuote = new
    {
        author = "Ada Lovelace",
        text = "That brain of mine is something more than merely mortal."
    };

    [Fact]
    public async Task EntraToken_WithAccessAsUserAndWriteScope_Returns201AndStoresEntraOwner()
    {
        Authorize(CreateEntraToken("access_as_user quotes.write", subject: "entra-42"));

        var response = await Client.PostAsJsonAsync("/api/quotes", ValidQuote);
        var id = (await ReadJsonAsync(response)).GetProperty("id").GetInt32();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var stored = await WithDbAsync(db => db.Quotes.FindAsync(id).AsTask());
        Assert.NotNull(stored);
        Assert.Equal("entra-42", stored.OwnerId);
        Assert.Equal(QuotesApiFactory.EntraIssuer, stored.OwnerIssuer);
    }

    [Fact]
    public async Task EntraToken_WithoutAccessAsUserScope_Returns403()
    {
        Authorize(CreateEntraToken("quotes.write"));

        var response = await Client.PostAsJsonAsync("/api/quotes", ValidQuote);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task EntraToken_WithoutAccessAsUserScope_CannotEditCollections()
    {
        Authorize(CreateEntraToken("collections.write", subject: "1"));

        var response = await Client.PostAsJsonAsync(
            "/api/collections", new { name = "My Favourites", ownerId = "1" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task TokenClaimingEntraIssuer_SignedWithInternalKey_Returns401()
    {
        // Signed with the app's own key but claiming to be from Entra:
        // neither scheme may accept it.
        Authorize(CreateEntraToken(
            "access_as_user quotes.write", signingKey: Factory.JwtKey));

        var response = await Client.PostAsJsonAsync("/api/quotes", ValidQuote);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task TokenSignedWithEntraKey_ButInternalIssuer_Returns401()
    {
        Authorize(CreateEntraToken(
            "access_as_user quotes.write", issuer: QuotesApiFactory.Issuer));

        var response = await Client.PostAsJsonAsync("/api/quotes", ValidQuote);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task EntraOwner_CanDeleteOwnQuote_ButSameSubjectFromInternalIssuerCannot()
    {
        // Ownership is (sub, iss): the same "sub" from the other issuer
        // is a different user.
        Authorize(CreateEntraToken("access_as_user quotes.write", subject: "1"));
        var created = await Client.PostAsJsonAsync("/api/quotes", ValidQuote);
        var id = (await ReadJsonAsync(created)).GetProperty("id").GetInt32();

        Authorize(CreateToken("quotes.write", subject: "1"));
        var internalDelete = await Client.DeleteAsync($"/api/quotes/{id}");

        Authorize(CreateEntraToken("access_as_user quotes.write", subject: "1"));
        var entraDelete = await Client.DeleteAsync($"/api/quotes/{id}");

        Assert.Equal(HttpStatusCode.Forbidden, internalDelete.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, entraDelete.StatusCode);
    }

    // ---------- Entra:AllowAnyAccount ----------

    // The directory that all personal Microsoft accounts belong to.
    private const string PersonalAccounts = "9188040d-6c67-4c5b-b112-36a304b66dad";

    private static string IssuerOf(string tenantId) =>
        $"https://login.microsoftonline.com/{tenantId}/v2.0";

    private HttpClient CreateClientWith(string setting, string value) =>
        Factory.WithWebHostBuilder(b => b.UseSetting(setting, value)).CreateClient();

    private static async Task<HttpStatusCode> PostQuoteAsync(HttpClient client, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = JsonContent.Create(ValidQuote)
        };
        request.Headers.Authorization = new("Bearer", token);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    [Fact]
    public async Task OtherDirectory_IsRefused_WhenAllowAnyAccountIsOff()
    {
        using var client = CreateClientWith("Entra:AllowAnyAccount", "false");
        const string scope = "access_as_user quotes.write";

        Assert.Equal(HttpStatusCode.Unauthorized, await PostQuoteAsync(client,
            CreateEntraToken(scope, issuer: IssuerOf(PersonalAccounts), tenantId: PersonalAccounts)));
        Assert.Equal(HttpStatusCode.Created, await PostQuoteAsync(client, CreateEntraToken(scope)));
    }

    [Fact]
    public async Task AllowAnyAccount_AcceptsEveryDirectory_AndStillUsersOfOurOwnApp()
    {
        const string scope = "access_as_user quotes.write";
        var own = Guid.Empty.ToString();

        Assert.Equal(HttpStatusCode.Created, await PostQuoteAsync(Client,
            CreateEntraToken(scope, issuer: IssuerOf(PersonalAccounts), tenantId: PersonalAccounts)));
        Assert.Equal(HttpStatusCode.Created, await PostQuoteAsync(Client,
            CreateEntraToken(scope, issuer: IssuerOf(own), tenantId: own)));
        Assert.Equal(HttpStatusCode.Created, await PostQuoteAsync(Client,
            CreateToken("quotes.write")));

        // The issuer that is stored tells users of different directories apart.
        Assert.True(await WithDbAsync(db =>
            db.Quotes.AnyAsync(q => q.OwnerIssuer == IssuerOf(PersonalAccounts))));
    }

    [Fact]
    public async Task AllowAnyAccount_StillRefusesInvalidTokens()
    {
        const string scope = "access_as_user quotes.write";
        var other = Guid.NewGuid().ToString();

        var rejected = new Dictionary<string, string>
        {
            ["no directory"] = CreateEntraToken(scope, issuer: IssuerOf(other)),
            ["directory does not match issuer"] =
                CreateEntraToken(scope, issuer: IssuerOf(other), tenantId: PersonalAccounts),
            ["directory is not an ID"] =
                CreateEntraToken(scope, issuer: IssuerOf("common"), tenantId: "common"),
            ["not Microsoft"] = CreateEntraToken(scope,
                issuer: $"https://evil.example/{other}/v2.0", tenantId: other),
            ["wrong key"] = CreateEntraToken(scope,
                issuer: IssuerOf(other), tenantId: other, signingKey: Factory.JwtKey)
        };

        foreach (var (name, token) in rejected)
        {
            var status = await PostQuoteAsync(Client, token);
            Assert.True(status == HttpStatusCode.Unauthorized, $"{name}: {status}");
        }

        Assert.Equal(HttpStatusCode.Forbidden, await PostQuoteAsync(Client,
            CreateEntraToken("quotes.write", issuer: IssuerOf(other), tenantId: other)));
    }

    [Fact]
    public async Task AllowAnyAccount_DoesNotLetAnotherDirectoryActAsTheGateway()
    {
        using var client = CreateClientWith("Gateway:Required", "true");

        async Task<HttpStatusCode> GetAsync(string gatewayToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/quotes");
            request.Headers.Add("X-Gateway-Authorization", $"Bearer {gatewayToken}");
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.Forbidden,
            await GetAsync(CreateGatewayToken(issuer: IssuerOf(Guid.NewGuid().ToString()))));
        Assert.Equal(HttpStatusCode.OK, await GetAsync(CreateGatewayToken()));
    }
}
