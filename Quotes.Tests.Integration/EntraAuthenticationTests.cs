using System.Net;
using System.Net.Http.Json;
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
}
