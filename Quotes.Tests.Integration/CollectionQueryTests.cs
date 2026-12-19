using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Quotes.Tests.Integration.Infrastructure;
using QuotesApi.Data;
using QuotesApi.Features.Collections;
using QuotesApi.Features.Collections.Queries;

namespace Quotes.Tests.Integration;

/// <summary>
/// Read side: GET /api/collections and GET /api/collections/{id}
/// return denormalized read models projected by SQL Server.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class CollectionQueryTests : IntegrationTestBase
{
    public CollectionQueryTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    private const string WriteScope = "collections.write";

    private async Task<int> CreateCollectionAsync(string name = "My Favourites")
    {
        var response = await Client.PostAsJsonAsync("/api/collections", new { name });

        response.EnsureSuccessStatusCode();
        return (await ReadJsonAsync(response)).GetProperty("id").GetInt32();
    }

    private async Task AddItemAsync(int collectionId, int quoteId)
    {
        var response = await Client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items", new { quoteId });

        response.EnsureSuccessStatusCode();
    }

    private static string[] PropertyNames(JsonElement element) =>
        element.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray();

    // ---------- GET /api/collections ----------

    [Fact]
    public async Task List_ReturnsOnlyTheCallersCollections_WithQuoteCounts()
    {
        var quote1 = await CreateQuoteViaApiAsync(text: "One.");
        var quote2 = await CreateQuoteViaApiAsync(text: "Two.");

        Authorize(CreateToken(WriteScope, subject: "2"));
        var othersId = await CreateCollectionAsync("Someone else's");
        await AddItemAsync(othersId, quote1);

        Authorize(CreateToken(WriteScope, subject: "1"));
        var firstId = await CreateCollectionAsync("First");
        var secondId = await CreateCollectionAsync("Second");
        await AddItemAsync(firstId, quote1);
        await AddItemAsync(firstId, quote2);

        var response = await Client.GetAsync("/api/collections");
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, body.GetArrayLength());

        var first = body[0];
        Assert.Equal(new[] { "id", "name", "quoteCount" }, PropertyNames(first));
        Assert.Equal(firstId, first.GetProperty("id").GetInt32());
        Assert.Equal("First", first.GetProperty("name").GetString());
        Assert.Equal(2, first.GetProperty("quoteCount").GetInt32());

        var second = body[1];
        Assert.Equal(secondId, second.GetProperty("id").GetInt32());
        Assert.Equal("Second", second.GetProperty("name").GetString());
        Assert.Equal(0, second.GetProperty("quoteCount").GetInt32());
    }

    [Fact]
    public async Task List_WithNoCollections_ReturnsEmptyArray()
    {
        Authorize(CreateToken(WriteScope));

        var response = await Client.GetAsync("/api/collections");
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JsonValueKind.Array, body.ValueKind);
        Assert.Equal(0, body.GetArrayLength());
    }

    [Fact]
    public async Task List_WithoutToken_Returns401()
    {
        var response = await Client.GetAsync("/api/collections");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task List_WithoutCollectionsWriteScope_Returns403()
    {
        Authorize(CreateToken("quotes.write"));

        var response = await Client.GetAsync("/api/collections");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ---------- GET /api/collections/{id} ----------

    [Fact]
    public async Task Details_ReturnsProjectedQuoteData_InAddedOrder()
    {
        var steve = await CreateQuoteViaApiAsync("Steve Jobs", "Stay hungry, stay foolish.");
        var ada = await CreateQuoteViaApiAsync("Ada Lovelace", "That brain of mine is something more than merely mortal.");
        Authorize(CreateToken(WriteScope));
        var collectionId = await CreateCollectionAsync("Inspiration");

        var firstAddedAt = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var secondAddedAt = firstAddedAt.AddMinutes(10);

        Clock.Set(firstAddedAt);
        await AddItemAsync(collectionId, ada);
        Clock.Set(secondAddedAt);
        await AddItemAsync(collectionId, steve);

        var response = await Client.GetAsync($"/api/collections/{collectionId}");
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new[] { "id", "name", "quoteCount", "quotes" }, PropertyNames(body));
        Assert.Equal(collectionId, body.GetProperty("id").GetInt32());
        Assert.Equal("Inspiration", body.GetProperty("name").GetString());
        Assert.Equal(2, body.GetProperty("quoteCount").GetInt32());

        var quotes = body.GetProperty("quotes");
        Assert.Equal(2, quotes.GetArrayLength());

        Assert.Equal(new[] { "addedAt", "author", "quoteId", "text" }, PropertyNames(quotes[0]));
        Assert.Equal(ada, quotes[0].GetProperty("quoteId").GetInt32());
        Assert.Equal("Ada Lovelace", quotes[0].GetProperty("author").GetString());
        Assert.Equal("That brain of mine is something more than merely mortal.",
            quotes[0].GetProperty("text").GetString());
        Assert.Equal(firstAddedAt.UtcDateTime, quotes[0].GetProperty("addedAt").GetDateTime());

        Assert.Equal(steve, quotes[1].GetProperty("quoteId").GetInt32());
        Assert.Equal("Steve Jobs", quotes[1].GetProperty("author").GetString());
        Assert.Equal("Stay hungry, stay foolish.", quotes[1].GetProperty("text").GetString());
        Assert.Equal(secondAddedAt.UtcDateTime, quotes[1].GetProperty("addedAt").GetDateTime());
    }

    [Fact]
    public async Task AddItem_StoresAddedAtFromTheInjectedClock()
    {
        var quoteId = await CreateQuoteViaApiAsync();
        Authorize(CreateToken(WriteScope));
        var collectionId = await CreateCollectionAsync();
        var fixedNow = new DateTimeOffset(2025, 6, 7, 8, 9, 10, TimeSpan.Zero);
        Clock.Set(fixedNow);

        await AddItemAsync(collectionId, quoteId);

        var stored = await WithDbAsync(db => db.Collections
            .Where(c => c.Id == collectionId)
            .SelectMany(c => c.Items)
            .Select(i => i.AddedAt)
            .SingleAsync());
        Assert.Equal(fixedNow.UtcDateTime, stored);
    }

    [Fact]
    public async Task Details_EmptyCollection_ReturnsZeroCountAndEmptyQuotes()
    {
        Authorize(CreateToken(WriteScope));
        var collectionId = await CreateCollectionAsync("Empty one");

        var response = await Client.GetAsync($"/api/collections/{collectionId}");
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Empty one", body.GetProperty("name").GetString());
        Assert.Equal(0, body.GetProperty("quoteCount").GetInt32());
        Assert.Equal(JsonValueKind.Array, body.GetProperty("quotes").ValueKind);
        Assert.Equal(0, body.GetProperty("quotes").GetArrayLength());
    }

    [Fact]
    public async Task Details_MissingCollection_Returns404()
    {
        Authorize(CreateToken(WriteScope));

        var response = await Client.GetAsync("/api/collections/9999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Details_WithoutToken_Returns401()
    {
        var response = await Client.GetAsync("/api/collections/1");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task DeletedQuote_IsLeftOutOfDetailsAndCounts_ButItsItemRowRemains()
    {
        // CollectionItems.QuoteId has no foreign key to Quotes, so deleting
        // a quote leaves its item rows behind. The read models skip them
        // consistently (QuoteCount == Quotes.Count).
        var kept = await CreateQuoteViaApiAsync(text: "Kept.");
        var deleted = await CreateQuoteViaApiAsync(text: "Deleted.");
        Authorize(CreateToken(WriteScope));
        var collectionId = await CreateCollectionAsync();
        await AddItemAsync(collectionId, kept);
        await AddItemAsync(collectionId, deleted);

        Authorize(CreateToken("quotes.write"));
        Assert.Equal(HttpStatusCode.NoContent,
            (await Client.DeleteAsync($"/api/quotes/{deleted}")).StatusCode);

        Authorize(CreateToken(WriteScope));
        var details = await ReadJsonAsync(
            await Client.GetAsync($"/api/collections/{collectionId}"));
        var list = await ReadJsonAsync(await Client.GetAsync("/api/collections"));

        Assert.Equal(1, details.GetProperty("quoteCount").GetInt32());
        var quote = Assert.Single(details.GetProperty("quotes").EnumerateArray());
        Assert.Equal(kept, quote.GetProperty("quoteId").GetInt32());
        Assert.Equal(1, list[0].GetProperty("quoteCount").GetInt32());

        // The dangling row is still there (existing integrity gap, reported,
        // not changed here), and the owner can still remove it.
        var itemRows = await WithDbAsync(db => db.Collections
            .Where(c => c.Id == collectionId)
            .SelectMany(c => c.Items)
            .CountAsync());
        Assert.Equal(2, itemRows);

        Assert.Equal(HttpStatusCode.NoContent,
            (await Client.DeleteAsync($"/api/collections/{collectionId}/items/{deleted}")).StatusCode);
    }

    // ---------- Query shape: one SQL statement, no N+1 ----------

    private sealed class CommandRecorder : DbCommandInterceptor
    {
        public List<string> Commands { get; } = new();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task ReadHandlers_EachRunASingleSqlStatement()
    {
        var quoteIds = new List<int>();
        for (var i = 0; i < 3; i++)
        {
            quoteIds.Add(await CreateQuoteViaApiAsync(text: $"Quote {i}."));
        }
        Authorize(CreateToken(WriteScope));
        var firstId = await CreateCollectionAsync("First");
        var secondId = await CreateCollectionAsync("Second");
        foreach (var quoteId in quoteIds)
        {
            await AddItemAsync(firstId, quoteId);
            await AddItemAsync(secondId, quoteId);
        }

        var connectionString = await WithDbAsync(db =>
            Task.FromResult(db.Database.GetConnectionString()!));
        var recorder = new CommandRecorder();
        await using var db = new QuotesDbContext(
            new DbContextOptionsBuilder<QuotesDbContext>()
                .UseSqlServer(connectionString)
                .AddInterceptors(recorder)
                .Options);
        var owner = new CollectionOwner("1", QuotesApiFactory.Issuer);

        var list = await new GetMyCollectionsHandler(db)
            .HandleAsync(new GetMyCollectionsQuery(owner), CancellationToken.None);

        Assert.Equal(2, list.Count);
        Assert.All(list, c => Assert.Equal(3, c.QuoteCount));
        Assert.Single(recorder.Commands);

        recorder.Commands.Clear();
        var details = await new GetCollectionDetailsHandler(db)
            .HandleAsync(new GetCollectionDetailsQuery(firstId, owner), CancellationToken.None);

        Assert.Equal(CollectionQueryStatus.Found, details.Status);
        Assert.Equal(3, details.Collection!.Quotes.Count);
        var sql = Assert.Single(recorder.Commands);
        // Only the read model's columns are selected, never the owner.
        Assert.DoesNotContain("SELECT [c].[OwnerId]", sql);
        // Nothing was tracked: no entities were materialized.
        Assert.Empty(db.ChangeTracker.Entries());
    }
}
