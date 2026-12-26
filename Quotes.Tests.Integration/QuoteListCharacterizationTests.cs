using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Quotes.Tests.Integration.Infrastructure;
using QuotesApi.Models;

namespace Quotes.Tests.Integration;

// Characterization tests for
//   GET /api/quotes?author=...&search=...&page=N&size=N
//
// They record what the endpoint does today. If one fails after a change, the
// public contract changed: decide whether that was intended before updating
// the expectation. The UI (QuoteUI) depends on these behaviours.
[Collection(SqlServerCollection.Name)]
public class QuoteListCharacterizationTests : IntegrationTestBase
{
    public QuoteListCharacterizationTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    // Helper method to seed quotes into the database and return their IDs.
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

    // Helper method to send a GET request and assert that the response is a 200 OK with a JSON array.
    private async Task<JsonElement> GetOkArrayAsync(string query)
    {
        var response = await Client.GetAsync($"/api/quotes?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(JsonValueKind.Array, body.ValueKind);
        return body;
    }

    // Helper method to extract the IDs from a JSON array of quotes.
    private static List<int> Ids(JsonElement array) =>
        array.EnumerateArray().Select(q => q.GetProperty("id").GetInt32()).ToList();

    // ---------- response structure ----------
    
    // test that the response is a plain JSON array with exactly four camelCase fields per quote.
    [Fact]
    public async Task Response_IsAPlainJsonArray_OfQuotesWithExactlyFourCamelCaseFields()
    {
        await SeedAsync(("Albert Einstein", "Life is like riding a bicycle."));

        var response = await Client.GetAsync("/api/quotes?author=Albert%20Einstein&search=bicycle&page=1&size=10");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);

        var body = await ReadJsonAsync(response);
        // No envelope: no items/total/page/size wrapper, no paging headers.
        Assert.Equal(JsonValueKind.Array, body.ValueKind);
        Assert.False(response.Headers.Contains("X-Total-Count"));
        Assert.False(response.Headers.Contains("Link"));

        var quote = Assert.Single(body.EnumerateArray());
        Assert.Equal(
            new[] { "author", "createdAt", "id", "text" },
            quote.EnumerateObject().Select(p => p.Name).Order().ToArray());
    }

    [Fact]
    public async Task Response_FieldTypes_AreNumberStringStringIsoUtcDate()
    {
        await SeedAsync(("Albert Einstein", "Life is like riding a bicycle."));

        var quote = (await GetOkArrayAsync("page=1&size=10"))[0];

        Assert.Equal(JsonValueKind.Number, quote.GetProperty("id").ValueKind);
        Assert.True(quote.GetProperty("id").TryGetInt32(out var id) && id > 0);
        Assert.Equal(JsonValueKind.String, quote.GetProperty("author").ValueKind);
        Assert.Equal("Albert Einstein", quote.GetProperty("author").GetString());
        Assert.Equal(JsonValueKind.String, quote.GetProperty("text").ValueKind);
        Assert.Equal("Life is like riding a bicycle.", quote.GetProperty("text").GetString());

        // createdAt: ISO-8601 string in UTC, written with a trailing "Z".
        var createdAt = quote.GetProperty("createdAt");
        Assert.Equal(JsonValueKind.String, createdAt.ValueKind);
        Assert.EndsWith("Z", createdAt.GetString());
        Assert.True(DateTimeOffset.TryParse(
            createdAt.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed));
        Assert.Equal(TimeSpan.Zero, parsed.Offset);
    }

    [Fact]
    public async Task Response_StoredValuesAreTrimmed_SoAuthorAndTextComeBackTrimmed()
    {
        await SeedAsync(("  Mark Twain  ", "  Get started.  "));

        var quote = (await GetOkArrayAsync("page=1&size=10"))[0];

        Assert.Equal("Mark Twain", quote.GetProperty("author").GetString());
        Assert.Equal("Get started.", quote.GetProperty("text").GetString());
    }

    // ---------- author filter (exact match, not a pattern) ----------

    [Fact]
    public async Task Author_IsAnExactMatch_NotContains()
    {
        var ids = await SeedAsync(
            ("Albert Einstein", "A"),
            ("Einstein", "B"),
            ("Albert Einstein Jr.", "C"));

        Assert.Equal([ids[0]], Ids(await GetOkArrayAsync("author=Albert%20Einstein")));
        Assert.Equal([ids[1]], Ids(await GetOkArrayAsync("author=Einstein")));
    }

    [Fact]
    public async Task Author_IsCaseInsensitive_AndIgnoresSurroundingSpaces()
    {
        // SQL Server's default *_CI_AS collation; the API trims the value.
        var ids = await SeedAsync(("Albert Einstein", "A"));

        Assert.Equal(ids, Ids(await GetOkArrayAsync("author=ALBERT%20einstein")));
        Assert.Equal(ids, Ids(await GetOkArrayAsync("author=Albert%20Einstein%20%20")));
        Assert.Equal(ids, Ids(await GetOkArrayAsync("author=%20Albert%20Einstein")));
    }

    [Theory]
    [InlineData("author=%")]    // raw, not percent-encoded
    [InlineData("author=%25")]  // "%" percent-encoded
    [InlineData("author=_")]
    [InlineData("author=%25%25")]
    [InlineData("author=%3Cscript%3E")]
    [InlineData("author=%25&search=xyz")]
    public async Task Author_WithSpecialCharacters_Returns400(string query)
    {
        var response = await Client.GetAsync($"/api/quotes?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>();
        Assert.Equal(["author"], problem!.Errors.Keys);
    }

    [Theory]
    [InlineData("author=")]
    [InlineData("author=%20%20")]
    [InlineData("search=")]
    public async Task BlankFilter_MeansNoFilter(string query)
    {
        await SeedAsync(("Albert Einstein", "A"), ("Mark Twain", "B"));

        Assert.Equal(2, (await GetOkArrayAsync(query)).GetArrayLength());
    }

    // ---------- author + search ----------

    [Fact]
    public async Task AuthorAndSearch_AreCombinedWithAnd()
    {
        var ids = await SeedAsync(
            ("Albert Einstein", "Life is like riding a bicycle."),
            ("Albert Einstein", "Imagination is more important than knowledge."),
            ("Mark Twain", "I rode a bicycle once."));

        Assert.Equal([ids[0]], Ids(await GetOkArrayAsync("author=Albert%20Einstein&search=bicycle")));
    }

    [Fact]
    public async Task Search_StillMatchesAuthorOrText_WhenAuthorIsAbsent()
    {
        var ids = await SeedAsync(("Xyz Writer", "A"), ("Someone", "about xyz"), ("Other", "C"));

        Assert.Equal([ids[0], ids[1]], Ids(await GetOkArrayAsync("search=XYZ")));
    }

    // ---------- pagination ----------

    [Fact]
    public async Task Paging_DefaultsToPage1Size10()
    {
        var ids = await SeedAsync(Enumerable.Range(1, 12).Select(i => ($"A{i}", $"T{i}")).ToArray());

        Assert.Equal(ids.Take(10), Ids(await GetOkArrayAsync("")));
    }

    [Fact]
    public async Task Paging_IsAppliedAfterFiltering_OrderedById_WithAShortLastPage()
    {
        var ids = await SeedAsync(
            ("Albert Einstein", "1"), ("Mark Twain", "x"),
            ("Albert Einstein", "2"), ("Mark Twain", "y"),
            ("Albert Einstein", "3"));
        var einstein = new[] { ids[0], ids[2], ids[4] };

        Assert.Equal(einstein.Take(2), Ids(await GetOkArrayAsync("author=Albert%20Einstein&page=1&size=2")));
        Assert.Equal(einstein.Skip(2), Ids(await GetOkArrayAsync("author=Albert%20Einstein&page=2&size=2")));
    }

    [Fact]
    public async Task Paging_PastTheEnd_Returns200WithAnEmptyArray()
    {
        await SeedAsync(("Albert Einstein", "1"));

        var response = await Client.GetAsync("/api/quotes?author=Albert%20Einstein&page=99&size=10");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("[]", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public async Task Paging_SizeBoundsOf1And100_AreAccepted(int size)
    {
        await SeedAsync(Enumerable.Range(1, 3).Select(i => ($"A{i}", $"T{i}")).ToArray());

        var body = await GetOkArrayAsync($"page=1&size={size}");

        Assert.Equal(Math.Min(size, 3), body.GetArrayLength());
    }

    // ---------- 4xx: ValidationProblemDetails ----------

    // Real scenario: a client sends paging values the API does not accept,
    // for example page=0 (pages start at 1) and size=101 (max 100), while
    // also sending a bad filter. Validation runs before any filtering, and
    // every invalid parameter is reported in one RFC 9457 problem document.
    [Fact]
    public async Task InvalidPaging_WithFilters_Returns400ValidationProblemDetails_ListingEveryInvalidParameter()
    {
        var response = await Client.GetAsync("/api/quotes?author=%25&search=xyz&page=0&size=101");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        // Raw shape: the standard keys plus "errors".
        var raw = await ReadJsonAsync(response);
        Assert.Equal(
            new[] { "errors", "status", "title", "type" },
            raw.EnumerateObject().Select(p => p.Name).Order().ToArray());
        Assert.Equal(
            new[] { "author", "page", "size" },
            raw.GetProperty("errors").EnumerateObject().Select(p => p.Name).Order().ToArray());

        // The body can be read only once, so deserialize the same JSON.
        var problem = raw.Deserialize<HttpValidationProblemDetails>(JsonSerializerOptions.Web);
        Assert.NotNull(problem);
        Assert.Equal(400, problem.Status);
        Assert.Equal("https://tools.ietf.org/html/rfc9110#section-15.5.1", problem.Type);
        Assert.Equal("One or more validation errors occurred.", problem.Title);
        Assert.Equal(["Page must be at least 1."], problem.Errors["page"]);
        Assert.Equal(["Size must be between 1 and 100."], problem.Errors["size"]);
    }

    // Real scenario: a client keeps clicking "Next" far past the end, or
    // builds the page number from an unchecked value, until the row offset
    // no longer fits in an int.
    [Fact]
    public async Task PageWhoseOffsetOverflows_Returns400ValidationProblemDetails()
    {
        // (214748366 - 1) * 10 = 2,147,483,650 > int.MaxValue.
        var response = await Client.GetAsync("/api/quotes?search=xyz&page=214748366&size=10");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var problem = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(["Page offset is too large."], problem.Errors["page"]);
        Assert.False(problem.Errors.ContainsKey("size"));
    }

    // Contrast: a page value that is not a number fails parameter binding
    // before the endpoint runs. It is still a 400, but NOT a ProblemDetails
    // document, so clients cannot rely on a JSON body for every 400.
    [Theory]
    [InlineData("page=abc")]
    [InlineData("size=ten")]
    public async Task NonNumericPaging_Returns400_WithAnEmptyBody_NotProblemDetails(string query)
    {
        var response = await Client.GetAsync($"/api/quotes?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("", await response.Content.ReadAsStringAsync());
        Assert.NotEqual("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
