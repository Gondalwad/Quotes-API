using System.Net;
using Quotes.Tests.Integration.Infrastructure;
using QuotesApi.Models;

namespace Quotes.Tests.Integration;

// GET /api/quotes is cached; adding or deleting a quote clears the cache.
[Collection(SqlServerCollection.Name)]
public class QuoteCacheTests : IntegrationTestBase
{
    public QuoteCacheTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    // Different sizes and filters, so each one has its own cache entry.
    private static readonly string[] Queries =
        ["", "?page=1&size=25", "?search=started", "?author=Mark%20Twain"];

    private async Task<int> CountAsync(string query) =>
        (await ReadJsonAsync(await Client.GetAsync($"/api/quotes{query}"))).GetArrayLength();

/// <summary>
///     Verifies that the second read of the same quote list comes from the cache and returns the same JSON.
/// </summary>
/// <returns></returns>
    [Fact]
    public async Task SecondRead_ComesFromTheCache_WithTheSameJson()
    {
        await CreateQuoteViaApiAsync(author: "Mark Twain", text: "Get started.");
        var first = await Client.GetStringAsync("/api/quotes");

        // Added behind the API's back, so nothing clears the cache.
        await WithDbAsync(db =>
        {
            db.Quotes.Add(Quote.Create("Other", "Text", "1", QuotesApiFactory.Issuer));
            return db.SaveChangesAsync();
        });

        Assert.Equal(first, await Client.GetStringAsync("/api/quotes"));
        // Another page size is another entry, so it reads the database.
        Assert.Equal(2, await CountAsync("?page=1&size=25"));
    }

/// <summary>
///     Verifies that adding and deleting a quote clears all cached quote lists.
/// </summary>
/// <returns></returns>
    [Fact]
    public async Task AddingAndDeletingAQuote_ClearsEveryCachedList()
    {
        foreach (var query in Queries)
            Assert.Equal(0, await CountAsync(query));

        var id = await CreateQuoteViaApiAsync(author: "Mark Twain", text: "Get started.");
        foreach (var query in Queries)
            Assert.Equal(1, await CountAsync(query));

        Authorize(CreateToken("quotes.write"));
        Assert.Equal(HttpStatusCode.NoContent,
            (await Client.DeleteAsync($"/api/quotes/{id}")).StatusCode);
        foreach (var query in Queries)
            Assert.Equal(0, await CountAsync(query));
    }
}
