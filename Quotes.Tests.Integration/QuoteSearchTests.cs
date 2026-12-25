using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Quotes.Tests.Integration.Infrastructure;
using QuotesApi.Models;

namespace Quotes.Tests.Integration;

// GET /api/quotes?search=...: case-insensitive "contains" match on Author
// or Text, applied before paging, results ordered by Id.
[Collection(SqlServerCollection.Name)]
public class QuoteSearchTests : IntegrationTestBase
{
    public QuoteSearchTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    private async Task<List<int>> SeedAsync(params (string Author, string Text)[] quotes)
    {
        return await WithDbAsync(async db =>
        {
            var entities = quotes
                .Select(q => Quote.Create(q.Author, q.Text, "owner-1", QuotesApiFactory.Issuer))
                .ToList();

            db.Quotes.AddRange(entities);
            await db.SaveChangesAsync();
            return entities.Select(e => e.Id).ToList();
        });
    }

    private async Task<List<Quote>> SearchAsync(string query)
    {
        var response = await Client.GetAsync($"/api/quotes?{query}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<Quote>>())!;
    }

    private static string Search(string term) => $"search={Uri.EscapeDataString(term)}";

    private async Task<(List<int> Ids, int Einstein1, int Einstein2, int Twain, int Jobs)> SeedSampleAsync()
    {
        var ids = await SeedAsync(
            ("Albert Einstein", "Imagination is more important than knowledge."),
            ("Mark Twain", "The secret of getting ahead is getting started."),
            ("Steve Jobs", "Stay hungry, stay foolish."),
            ("Albert Einstein", "Life is like riding a bicycle."));

        return (ids, ids[0], ids[3], ids[1], ids[2]);
    }

    // ---------- matching ----------

    [Fact]
    public async Task Search_MatchesAuthor()
    {
        var s = await SeedSampleAsync();

        var quotes = await SearchAsync(Search("Einstein"));

        Assert.Equal(new[] { s.Einstein1, s.Einstein2 }, quotes.Select(q => q.Id));
    }

    [Fact]
    public async Task Search_MatchesText()
    {
        var s = await SeedSampleAsync();

        var quotes = await SearchAsync(Search("foolish"));

        Assert.Equal(new[] { s.Jobs }, quotes.Select(q => q.Id));
    }

    [Fact]
    public async Task Search_MatchesAuthorOrText_AndReturnsEachQuoteOnce()
    {
        var ids = await SeedAsync(
            ("Stay Author", "Stay text"),       // matches both columns
            ("Someone", "Please stay here."),   // text only
            ("Stayton", "Unrelated."),          // author only
            ("Nobody", "No match."));

        var quotes = await SearchAsync(Search("stay"));

        Assert.Equal(new[] { ids[0], ids[1], ids[2] }, quotes.Select(q => q.Id));
    }

    [Fact]
    public async Task Search_MatchesInTheMiddleOfAWord()
    {
        var s = await SeedSampleAsync();

        var quotes = await SearchAsync(Search("magin"));

        Assert.Equal(new[] { s.Einstein1 }, quotes.Select(q => q.Id));
    }

    [Theory]
    [InlineData("einstein")]
    [InlineData("EINSTEIN")]
    [InlineData("eInStEiN")]
    public async Task Search_IsCaseInsensitive(string term)
    {
        var s = await SeedSampleAsync();

        var quotes = await SearchAsync(Search(term));

        Assert.Equal(new[] { s.Einstein1, s.Einstein2 }, quotes.Select(q => q.Id));
    }

    [Fact]
    public async Task Search_MatchesMultiWordPhrase()
    {
        var s = await SeedSampleAsync();

        var quotes = await SearchAsync(Search("getting ahead"));

        Assert.Equal(new[] { s.Twain }, quotes.Select(q => q.Id));
    }

    [Fact]
    public async Task Search_MatchesNonAsciiText()
    {
        var ids = await SeedAsync(
            ("Søren Kierkegaard", "Life can only be understood backwards."),
            ("Mark Twain", "Ünïcödé “quoted” text — with a dash."));

        Assert.Equal(new[] { ids[0] }, (await SearchAsync(Search("Søren"))).Select(q => q.Id));
        Assert.Equal(new[] { ids[1] }, (await SearchAsync(Search("“quoted”"))).Select(q => q.Id));
    }

    [Fact]
    public async Task Search_NoMatch_ReturnsEmptyArray()
    {
        await SeedSampleAsync();

        var response = await Client.GetAsync($"/api/quotes?{Search("zzz-no-such-quote")}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("[]", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Search_EmptyTable_ReturnsEmptyArray()
    {
        var quotes = await SearchAsync(Search("anything"));

        Assert.Empty(quotes);
    }

    // ---------- no search term ----------

    [Fact]
    public async Task NoSearchParameter_ReturnsAllQuotes()
    {
        var s = await SeedSampleAsync();

        var quotes = await SearchAsync("page=1&size=10");

        Assert.Equal(s.Ids, quotes.Select(q => q.Id));
    }

    [Fact]
    public async Task EmptySearchParameter_ReturnsAllQuotes()
    {
        var s = await SeedSampleAsync();

        var quotes = await SearchAsync("search=");

        Assert.Equal(s.Ids, quotes.Select(q => q.Id));
    }

    // ---------- paging and ordering with a search ----------

    [Fact]
    public async Task Search_IsAppliedBeforePaging_AndResultsAreOrderedById()
    {
        // 15 matches interleaved with 15 non-matches.
        var seeded = new List<(string, string)>();
        for (var i = 1; i <= 15; i++)
        {
            seeded.Add(($"Match Author {i}", $"needle {i}"));
            seeded.Add(($"Other Author {i}", $"hay {i}"));
        }
        var ids = await SeedAsync(seeded.ToArray());
        var matchIds = ids.Where((_, index) => index % 2 == 0).ToList();

        var page1 = await SearchAsync($"{Search("needle")}&page=1&size=10");
        var page2 = await SearchAsync($"{Search("needle")}&page=2&size=10");
        var page3 = await SearchAsync($"{Search("needle")}&page=3&size=10");

        Assert.Equal(matchIds.Take(10), page1.Select(q => q.Id));
        Assert.Equal(matchIds.Skip(10), page2.Select(q => q.Id));
        Assert.Empty(page3);
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("size=0")]
    [InlineData("size=101")]
    public async Task Search_WithInvalidPagination_StillReturnsValidationProblem(string paging)
    {
        await SeedSampleAsync();

        var response = await Client.GetAsync($"/api/quotes?{Search("Einstein")}&{paging}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.NotEmpty(problem.Errors);
    }

    // ---------- response shape ----------

    [Fact]
    public async Task Search_ReturnsFullQuotes_IncludingCreatedAt()
    {
        var s = await SeedSampleAsync();
        var expected = await WithDbAsync(db => db.Quotes.AsNoTracking().SingleAsync(q => q.Id == s.Jobs));

        var quote = Assert.Single(await SearchAsync(Search("foolish")));

        Assert.Equal(expected.Author, quote.Author);
        Assert.Equal(expected.Text, quote.Text);
        Assert.Equal(expected.OwnerId, quote.OwnerId);
        Assert.Equal(expected.OwnerIssuer, quote.OwnerIssuer);
        Assert.Equal(expected.CreatedAt, quote.CreatedAt);
    }

    // ---------- safety ----------

    [Theory]
    [InlineData("'; DROP TABLE Quotes; --")]
    [InlineData("' OR '1'='1")]
    [InlineData("\" OR 1=1 --")]
    public async Task Search_SqlInjectionAttempt_IsTreatedAsPlainText(string term)
    {
        var s = await SeedSampleAsync();

        var quotes = await SearchAsync(Search(term));

        Assert.Empty(quotes);
        Assert.Equal(s.Ids.Count, await WithDbAsync(db => db.Quotes.CountAsync()));
    }

    [Fact]
    public async Task Search_ForAQuoteContainingAnApostrophe_FindsIt()
    {
        var ids = await SeedAsync(
            ("Grace Hopper", "It's easier to ask forgiveness than permission."),
            ("Other", "Its own thing."));

        var quotes = await SearchAsync(Search("It's"));

        Assert.Equal(new[] { ids[0] }, quotes.Select(q => q.Id));
    }

    // LIKE treats %, _ and [ as patterns. A search box should match them
    // literally: "100%" must not match "1000 times".
    [Theory]
    [InlineData("100%")]
    [InlineData("a_b")]
    [InlineData("[x]")]
    public async Task Search_SpecialLikeCharacters_AreMatchedLiterally(string term)
    {
        var ids = await SeedAsync(
            ("Literal", "Give 100% and a_b and [x] here."),
            ("Decoy", "Done 1000 times, axb and x alone."));

        var quotes = await SearchAsync(Search(term));

        Assert.Equal(new[] { ids[0] }, quotes.Select(q => q.Id));
    }

    [Fact]
    public async Task Search_PercentSign_DoesNotReturnEverything()
    {
        await SeedSampleAsync();

        var quotes = await SearchAsync(Search("%"));

        Assert.Empty(quotes);
    }
}
