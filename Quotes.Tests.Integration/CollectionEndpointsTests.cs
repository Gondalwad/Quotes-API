using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Quotes.Tests.Integration.Infrastructure;

namespace Quotes.Tests.Integration;

[Collection(SqlServerCollection.Name)]
public class CollectionEndpointsTests : IntegrationTestBase
{
    public CollectionEndpointsTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    private const string WriteScope = "collections.write";

    private async Task<int> CreateCollectionAsync(string name = "My Favourites")
    {
        var response = await Client.PostAsJsonAsync(
            "/api/collections", new { name, ownerId = "1" });

        response.EnsureSuccessStatusCode();
        return (await ReadJsonAsync(response)).GetProperty("id").GetInt32();
    }

    // ---------- POST /api/collections ----------

    [Fact]
    public async Task Create_WithoutToken_Returns401()
    {
        var response = await Client.PostAsJsonAsync(
            "/api/collections", new { name = "My Favourites", ownerId = "1" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithoutCollectionsWriteScope_Returns403()
    {
        Authorize(CreateToken("quotes.write"));

        var response = await Client.PostAsJsonAsync(
            "/api/collections", new { name = "My Favourites", ownerId = "1" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Create_Valid_Returns201WithLocation()
    {
        Authorize(CreateToken(WriteScope));

        var response = await Client.PostAsJsonAsync(
            "/api/collections", new { name = "My Favourites", ownerId = "1" });
        var body = await ReadJsonAsync(response);
        var id = body.GetProperty("id").GetInt32();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal($"/api/collections/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal("My Favourites", body.GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("   ")]
    public async Task Create_InvalidName_ReturnsValidationProblemDetails(string name)
    {
        Authorize(CreateToken(WriteScope));

        var response = await Client.PostAsJsonAsync(
            "/api/collections", new { name, ownerId = "1" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json",
            response.Content.Headers.ContentType?.MediaType);

        var problem = await response.Content
            .ReadFromJsonAsync<HttpValidationProblemDetails>();

        Assert.NotNull(problem);
        Assert.Contains("name", problem.Errors.Keys);
    }

    // ---------- POST /api/collections/{id}/items ----------

    [Fact]
    public async Task AddItem_ExistingQuote_Returns200WithItem()
    {
        var quoteId = await CreateQuoteViaApiAsync();
        Authorize(CreateToken(WriteScope));
        var collectionId = await CreateCollectionAsync();

        var response = await Client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items", new { quoteId });
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = body.GetProperty("items");
        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal(quoteId, items[0].GetProperty("quoteId").GetInt32());
    }

    [Fact]
    public async Task AddItem_DuplicateQuote_Returns409()
    {
        var quoteId = await CreateQuoteViaApiAsync();
        Authorize(CreateToken(WriteScope));
        var collectionId = await CreateCollectionAsync();

        await Client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items", new { quoteId });
        var duplicate = await Client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items", new { quoteId });

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    [Fact]
    public async Task AddItem_MissingQuote_Returns404()
    {
        Authorize(CreateToken(WriteScope));
        var collectionId = await CreateCollectionAsync();

        var response = await Client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items", new { quoteId = 9999 });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AddItem_MissingCollection_Returns404()
    {
        var quoteId = await CreateQuoteViaApiAsync();
        Authorize(CreateToken(WriteScope));

        var response = await Client.PostAsJsonAsync(
            "/api/collections/9999/items", new { quoteId });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AddItem_WithoutToken_Returns401()
    {
        var response = await Client.PostAsJsonAsync(
            "/api/collections/1/items", new { quoteId = 1 });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---------- DELETE /api/collections/{id}/items/{quoteId} ----------

    [Fact]
    public async Task RemoveItem_Existing_Returns204AndPersists()
    {
        var quoteId = await CreateQuoteViaApiAsync();
        Authorize(CreateToken(WriteScope));
        var collectionId = await CreateCollectionAsync();
        await Client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items", new { quoteId });

        var response = await Client.DeleteAsync(
            $"/api/collections/{collectionId}/items/{quoteId}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        var remaining = await WithDbAsync(db =>
            Task.FromResult(db.Collections
                .Where(c => c.Id == collectionId)
                .SelectMany(c => c.Items)
                .Count()));
        Assert.Equal(0, remaining);
    }

    [Fact]
    public async Task RemoveItem_NotInCollection_Returns404()
    {
        Authorize(CreateToken(WriteScope));
        var collectionId = await CreateCollectionAsync();

        var response = await Client.DeleteAsync(
            $"/api/collections/{collectionId}/items/9999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task RemoveItem_MissingCollection_Returns404()
    {
        Authorize(CreateToken(WriteScope));

        var response = await Client.DeleteAsync("/api/collections/9999/items/1");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task RemoveItem_WithoutToken_Returns401()
    {
        var response = await Client.DeleteAsync("/api/collections/1/items/1");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---------- DELETE /api/collections/{id} ----------

    [Fact]
    public async Task Delete_ByOwner_Returns204AndRemovesCollectionWithItems()
    {
        var quoteId = await CreateQuoteViaApiAsync();
        Authorize(CreateToken(WriteScope, subject: "1"));
        var collectionId = await CreateCollectionAsync();
        await Client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items", new { quoteId });

        var response = await Client.DeleteAsync($"/api/collections/{collectionId}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var remaining = await WithDbAsync(db =>
            db.Collections.CountAsync(c => c.Id == collectionId));
        var orphanedItems = await WithDbAsync(db =>
            db.Database.SqlQuery<int>(
                $"SELECT COUNT(*) AS [Value] FROM CollectionItems WHERE CollectionId = {collectionId}")
                .SingleAsync());
        Assert.Equal(0, remaining);
        Assert.Equal(0, orphanedItems);
        // The quote itself is not part of the collection aggregate.
        Assert.Equal(HttpStatusCode.OK,
            (await Client.GetAsync($"/api/quotes/{quoteId}")).StatusCode);
    }

    [Fact]
    public async Task Delete_ByNonOwner_Returns403AndCollectionRemains()
    {
        Authorize(CreateToken(WriteScope, subject: "1"));
        var collectionId = await CreateCollectionAsync();

        Authorize(CreateToken(WriteScope, subject: "2"));
        var response = await Client.DeleteAsync($"/api/collections/{collectionId}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var remaining = await WithDbAsync(db =>
            db.Collections.CountAsync(c => c.Id == collectionId));
        Assert.Equal(1, remaining);
    }

    [Fact]
    public async Task Delete_MissingCollection_Returns404()
    {
        Authorize(CreateToken(WriteScope));

        var response = await Client.DeleteAsync("/api/collections/9999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Delete_WithoutCollectionsWriteScope_Returns403()
    {
        Authorize(CreateToken(WriteScope));
        var collectionId = await CreateCollectionAsync();

        Authorize(CreateToken("quotes.write"));
        var response = await Client.DeleteAsync($"/api/collections/{collectionId}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Delete_WithoutToken_Returns401()
    {
        var response = await Client.DeleteAsync("/api/collections/1");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
