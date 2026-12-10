using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Quotes.Tests.Integration.Infrastructure;

namespace Quotes.Tests.Integration;

[Collection(SqlServerCollection.Name)]
public class QuoteEndpointsTests : IntegrationTestBase
{
    public QuoteEndpointsTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    private static readonly object ValidQuote =
        new { author = "Steve Jobs", text = "Stay hungry, stay foolish." };

    // ---------- GET /api/quotes ----------

    [Fact]
    public async Task GetAll_ReturnsPagedQuotesInIdOrder()
    {
        for (var i = 1; i <= 3; i++)
            await CreateQuoteViaApiAsync(author: $"Author {i}", text: $"Text {i}");

        var response = await Client.GetAsync("/api/quotes?page=2&size=2");
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, body.GetArrayLength());
        Assert.Equal("Author 3", body[0].GetProperty("author").GetString());
    }

    [Theory]
    [InlineData("page=0&size=10", "page")]
    [InlineData("page=1&size=0", "size")]
    [InlineData("page=1&size=101", "size")]
    public async Task GetAll_InvalidPagination_ReturnsValidationProblemDetails(
        string query, string expectedErrorKey)
    {
        var response = await Client.GetAsync($"/api/quotes?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json",
            response.Content.Headers.ContentType?.MediaType);

        var problem = await response.Content
            .ReadFromJsonAsync<HttpValidationProblemDetails>();

        Assert.NotNull(problem);
        Assert.Equal(400, problem.Status);
        Assert.True(problem.Errors.ContainsKey(expectedErrorKey));
    }

    // ---------- GET /api/quotes/{id} ----------

    [Fact]
    public async Task GetById_Existing_ReturnsQuote()
    {
        var id = await CreateQuoteViaApiAsync();

        var response = await Client.GetAsync($"/api/quotes/{id}");
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(id, body.GetProperty("id").GetInt32());
        Assert.Equal("Steve Jobs", body.GetProperty("author").GetString());
    }

    [Fact]
    public async Task GetById_Missing_Returns404()
    {
        var response = await Client.GetAsync("/api/quotes/9999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---------- POST /api/quotes ----------

    [Fact]
    public async Task Create_WithoutToken_Returns401()
    {
        var response = await Client.PostAsJsonAsync("/api/quotes", ValidQuote);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithExpiredToken_Returns401()
    {
        Authorize(CreateToken("quotes.write", expired: true));

        var response = await Client.PostAsJsonAsync("/api/quotes", ValidQuote);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithTokenSignedByAnotherKey_Returns401()
    {
        var foreignKey = Convert.ToBase64String(
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

        Authorize(CreateToken("quotes.write", signingKey: foreignKey));

        var response = await Client.PostAsJsonAsync("/api/quotes", ValidQuote);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithoutQuotesWriteScope_Returns403()
    {
        Authorize(CreateToken("quotes.read"));

        var response = await Client.PostAsJsonAsync("/api/quotes", ValidQuote);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Create_InvalidBody_ReturnsValidationProblemDetails()
    {
        Authorize(CreateToken("quotes.write"));

        var response = await Client.PostAsJsonAsync(
            "/api/quotes", new { author = "  ", text = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json",
            response.Content.Headers.ContentType?.MediaType);

        var problem = await response.Content
            .ReadFromJsonAsync<HttpValidationProblemDetails>();

        Assert.NotNull(problem);
        Assert.Contains("author", problem.Errors.Keys);
        Assert.Contains("text", problem.Errors.Keys);

        var count = await WithDbAsync(db => Task.FromResult(db.Quotes.Count()));
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task Create_Valid_Returns201WithLocationAndPersistsOwner()
    {
        Authorize(CreateToken("quotes.write", subject: "42"));

        var response = await Client.PostAsJsonAsync("/api/quotes", ValidQuote);
        var body = await ReadJsonAsync(response);
        var id = body.GetProperty("id").GetInt32();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal($"/api/quotes/{id}", response.Headers.Location?.OriginalString);

        var stored = await WithDbAsync(db => db.Quotes.FindAsync(id).AsTask());
        Assert.NotNull(stored);
        Assert.Equal("42", stored.OwnerId);
        Assert.Equal(QuotesApiFactory.Issuer, stored.OwnerIssuer);
    }

    // ---------- DELETE /api/quotes/{id} ----------

    [Fact]
    public async Task Delete_WithoutToken_Returns401()
    {
        var id = await CreateQuoteViaApiAsync();

        var response = await Client.DeleteAsync($"/api/quotes/{id}");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Delete_ByOwner_Returns204AndQuoteIsGone()
    {
        var id = await CreateQuoteViaApiAsync(subject: "1");
        Authorize(CreateToken("quotes.write", subject: "1"));

        var response = await Client.DeleteAsync($"/api/quotes/{id}");
        var followUp = await Client.GetAsync($"/api/quotes/{id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, followUp.StatusCode);
    }

    [Fact]
    public async Task Delete_ByNonOwner_Returns403AndQuoteRemains()
    {
        var id = await CreateQuoteViaApiAsync(subject: "1");
        Authorize(CreateToken("quotes.write", subject: "2"));

        var response = await Client.DeleteAsync($"/api/quotes/{id}");
        var followUp = await Client.GetAsync($"/api/quotes/{id}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, followUp.StatusCode);
    }

    [Fact]
    public async Task Delete_Missing_Returns404()
    {
        Authorize(CreateToken("quotes.write"));

        var response = await Client.DeleteAsync("/api/quotes/9999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
