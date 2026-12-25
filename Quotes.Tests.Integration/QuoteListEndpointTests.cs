using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Quotes.Tests.Integration.Infrastructure;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Repositories;
using Xunit.Abstractions;

namespace Quotes.Tests.Integration;

/// <summary>
/// GET /api/quotes, whose read is now done with Dapper. The original
/// EF Core query is kept here as the reference the Dapper read must match.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class QuoteListEndpointTests : IntegrationTestBase
{
    private readonly ITestOutputHelper _output;

    public QuoteListEndpointTests(
        SqlServerContainerFixture sqlServer, ITestOutputHelper output) : base(sqlServer)
    {
        _output = output;
    }

    // The original EF Core implementation of QuoteRepository.GetAllAsync.
    private static IQueryable<Quote> OriginalEfQuery(QuotesDbContext db, int page, int size) =>
        db.Quotes
            .AsNoTracking()
            .OrderBy(q => q.Id)
            .Skip((page - 1) * size)
            .Take(size);

    private static readonly string[] QuoteJsonProperties =
        { "author", "createdAt", "id", "ownerId", "ownerIssuer", "text" };

    /// <summary>
    /// Seeds <paramref name="count"/> quotes, deletes two so the ids have
    /// gaps, and adds one with NULL owner columns. Returns the ids in order.
    /// </summary>
    private async Task<List<int>> SeedQuotesAsync(int count = 25)
    {
        return await WithDbAsync(async db =>
        {
            for (var i = 1; i <= count; i++)
            {
                db.Quotes.Add(Quote.Create(
                    $"Author {i:D2} Ünïcödé", $"Text {i} — “quoted”", $"owner-{i}", QuotesApiFactory.Issuer));
            }
            await db.SaveChangesAsync();

            var gaps = await db.Quotes
                .Where(q => q.Author.StartsWith("Author 03") || q.Author.StartsWith("Author 07"))
                .ToListAsync();
            db.Quotes.RemoveRange(gaps);

            // Owner columns are nullable in the schema.
            db.Quotes.Add(new Quote { Author = "No Owner", Text = "Owner columns are NULL." });
            await db.SaveChangesAsync();

            return await db.Quotes.OrderBy(q => q.Id).Select(q => q.Id).ToListAsync();
        });
    }

    private async Task<List<Quote>> GetQuotesAsync(string query)
    {
        var response = await Client.GetAsync($"/api/quotes{query}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<Quote>>())!;
    }

    private static void AssertSameQuotes(IReadOnlyList<Quote> expected, IReadOnlyList<Quote> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Id, actual[i].Id);
            Assert.Equal(expected[i].Author, actual[i].Author);
            Assert.Equal(expected[i].Text, actual[i].Text);
            Assert.Equal(expected[i].OwnerId, actual[i].OwnerId);
            Assert.Equal(expected[i].OwnerIssuer, actual[i].OwnerIssuer);
            Assert.Equal(expected[i].CreatedAt, actual[i].CreatedAt);
        }
    }

    // ---------- equivalence with the original EF Core query ----------

    [Theory]
    [InlineData(1, 10)]
    [InlineData(2, 10)]
    [InlineData(3, 10)]   // partial last page (24 rows)
    [InlineData(1, 100)]  // everything
    [InlineData(1, 1)]
    [InlineData(24, 1)]   // last single row: the NULL-owner quote
    [InlineData(4, 10)]   // beyond the end
    public async Task GetAll_ReturnsExactlyWhatTheOriginalEfQueryReturns(int page, int size)
    {
        await SeedQuotesAsync();
        var expected = await WithDbAsync(db =>
            OriginalEfQuery(db, page, size).ToListAsync());

        var actual = await GetQuotesAsync($"?page={page}&size={size}");

        AssertSameQuotes(expected, actual);
    }

    [Fact]
    public async Task OriginalEfSql_AndDapperSql_SelectTheSameColumnsOrderAndPaging()
    {
        var efSql = await WithDbAsync(db =>
            Task.FromResult(OriginalEfQuery(db, page: 1, size: 100).ToQueryString()));

        _output.WriteLine("Original EF Core ToQueryString():");
        _output.WriteLine(efSql);
        _output.WriteLine("");
        _output.WriteLine("Dapper (QuoteRepository.GetAllSql):");
        _output.WriteLine(QuoteRepository.GetAllSql);

        foreach (var fragment in new[]
                 {
                     "SELECT [q].[Id], [q].[Author], [q].[CreatedAt], [q].[OwnerId], [q].[OwnerIssuer], [q].[Text]",
                     "FROM [Quotes] AS [q]",
                     "ORDER BY [q].[Id]",
                     "ROWS FETCH NEXT"
                 })
        {
            Assert.Contains(fragment, efSql);
            Assert.Contains(fragment, QuoteRepository.GetAllSql);
        }
    }

    // ---------- response structure ----------

    [Fact]
    public async Task GetAll_ResponseKeepsTheQuoteJsonShape_IncludingNullOwners()
    {
        await SeedQuotesAsync();

        var response = await Client.GetAsync("/api/quotes?page=1&size=100");
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JsonValueKind.Array, body.ValueKind);
        Assert.Equal(24, body.GetArrayLength());

        foreach (var quote in body.EnumerateArray())
        {
            Assert.Equal(QuoteJsonProperties,
                quote.EnumerateObject().Select(p => p.Name).Order());
        }

        var first = body[0];
        Assert.Equal("Author 01 Ünïcödé", first.GetProperty("author").GetString());
        Assert.Equal("Text 1 — “quoted”", first.GetProperty("text").GetString());
        Assert.Equal("owner-1", first.GetProperty("ownerId").GetString());
        Assert.Equal(QuotesApiFactory.Issuer, first.GetProperty("ownerIssuer").GetString());

        var last = body[23];
        Assert.Equal("No Owner", last.GetProperty("author").GetString());
        Assert.Equal(JsonValueKind.Null, last.GetProperty("ownerId").ValueKind);
        Assert.Equal(JsonValueKind.Null, last.GetProperty("ownerIssuer").ValueKind);
    }

    // ---------- pagination and ordering ----------

    [Fact]
    public async Task GetAll_WithoutQueryString_ReturnsFirstTenInIdOrder()
    {
        var ids = await SeedQuotesAsync();

        var quotes = await GetQuotesAsync("");

        Assert.Equal(ids.Take(10), quotes.Select(q => q.Id));
    }

    [Fact]
    public async Task GetAll_ConsecutivePages_AreOrderedById_DoNotOverlap_AndCoverAllRows()
    {
        var ids = await SeedQuotesAsync();

        var pages = new List<List<Quote>>();
        for (var page = 1; page <= 3; page++)
        {
            pages.Add(await GetQuotesAsync($"?page={page}&size=10"));
        }

        Assert.Equal(new[] { 10, 10, 4 }, pages.Select(p => p.Count));
        var returnedIds = pages.SelectMany(p => p).Select(q => q.Id).ToList();
        Assert.Equal(ids, returnedIds);
        Assert.Equal(returnedIds.Order(), returnedIds);
    }

    [Fact]
    public async Task GetAll_PageBeyondTheEnd_ReturnsEmptyArray()
    {
        await SeedQuotesAsync();

        var response = await Client.GetAsync("/api/quotes?page=4&size=10");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("[]", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task GetAll_EmptyTable_ReturnsEmptyArray()
    {
        var response = await Client.GetAsync("/api/quotes?page=1&size=100");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("[]", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("page=-1&size=10", "page")]
    [InlineData("page=2147483647&size=100", "page")] // offset would overflow
    public async Task GetAll_MoreInvalidPagination_ReturnsValidationProblemDetails(
        string query, string errorKey)
    {
        var response = await Client.GetAsync($"/api/quotes?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content
            .ReadFromJsonAsync<Microsoft.AspNetCore.Http.HttpValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains(errorKey, problem.Errors.Keys);
    }

    // ---------- repository ----------

    [Fact]
    public async Task Repository_GetAllAsync_PropagatesCancellation()
    {
        await SeedQuotesAsync();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        using var scope = Factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IQuoteRepository>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => repository.GetAllAsync(1, 10, search: null, cancelled.Token));
    }

    [Fact]
    public async Task Repository_GetAllAsync_ReadsTheSameDatabaseAsEfCore()
    {
        // Written through EF Core, read back through Dapper in the same scope.
        using var scope = Factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IQuoteRepository>();
        var created = await repository.AddAsync(
            Quote.Create("Grace Hopper", "It's easier to ask forgiveness.", "1", QuotesApiFactory.Issuer),
            CancellationToken.None);

        var quotes = await repository.GetAllAsync(1, 10, search: null, CancellationToken.None);

        var quote = Assert.Single(quotes);
        Assert.Equal(created.Id, quote.Id);
        Assert.Equal("Grace Hopper", quote.Author);
    }
}
