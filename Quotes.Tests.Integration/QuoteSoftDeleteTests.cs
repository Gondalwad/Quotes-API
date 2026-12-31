using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Quotes.Tests.Integration.Infrastructure;

namespace Quotes.Tests.Integration;

// DELETE /api/quotes/{id} keeps the row, and no endpoint returns it again.
[Collection(SqlServerCollection.Name)]
public class QuoteSoftDeleteTests : IntegrationTestBase
{
    public QuoteSoftDeleteTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    private async Task<int> CreateDeletedQuoteAsync(string author, string text)
    {
        var id = await CreateQuoteViaApiAsync(author: author, text: text);
        Authorize(CreateToken("quotes.write"));
        Assert.Equal(HttpStatusCode.NoContent,
            (await Client.DeleteAsync($"/api/quotes/{id}")).StatusCode);
        return id;
    }

    [Fact]
    public async Task Delete_KeepsTheRow_MarkedAsDeleted()
    {
        var id = await CreateDeletedQuoteAsync("Mark Twain", "Get started.");

        var stored = await WithDbAsync(db => db.Quotes
            .IgnoreQueryFilters()
            .AsNoTracking()
            .SingleAsync(q => q.Id == id));

        Assert.True(stored.IsDeleted);
        Assert.Equal("Mark Twain", stored.Author);
        Assert.Equal("Get started.", stored.Text);
    }

    [Fact]
    public async Task Delete_Twice_Returns404TheSecondTime()
    {
        var id = await CreateDeletedQuoteAsync("Mark Twain", "Get started.");

        var second = await Client.DeleteAsync($"/api/quotes/{id}");

        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode);
    }

    // The list is read with Dapper, which EF Core's query filter does not cover.
    [Theory]
    [InlineData("")]
    [InlineData("?search=started")]
    [InlineData("?author=Mark%20Twain")]
    [InlineData("?author=Mark%20Twain&search=started")]
    [InlineData("?page=1&size=1")] // deleted quotes do not take up a place on a page
    public async Task List_LeavesOutDeletedQuotes(string query)
    {
        await CreateDeletedQuoteAsync("Mark Twain", "Get started.");
        var kept = await CreateQuoteViaApiAsync(author: "Mark Twain", text: "Get started again.");

        var body = await ReadJsonAsync(await Client.GetAsync($"/api/quotes{query}"));

        var quote = Assert.Single(body.EnumerateArray());
        Assert.Equal(kept, quote.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task DeletedQuote_CannotBeAddedToACollection()
    {
        var id = await CreateDeletedQuoteAsync("Mark Twain", "Get started.");
        Authorize(CreateToken("collections.write"));
        var created = await ReadJsonAsync(
            await Client.PostAsJsonAsync("/api/collections", new { name = "Mine" }));
        var collectionId = created.GetProperty("id").GetInt32();

        var response = await Client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items", new { quoteId = id });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---------- the script for Azure SQL ----------

    private Task<string> ColumnAsync() => WithDbAsync(db => db.Database
        .SqlQueryRaw<string>("""
            SELECT CONCAT(TYPE_NAME(c.user_type_id), '|', c.is_nullable, '|', d.definition) AS [Value]
            FROM sys.columns c
            LEFT JOIN sys.default_constraints d ON d.object_id = c.default_object_id
            WHERE c.object_id = OBJECT_ID('dbo.Quotes') AND c.name = 'IsDeleted'
            """).SingleAsync());

    [Fact]
    public async Task Script_GivesTheSameColumnAsTheMigration_AndCanRunTwice()
    {
        var id = await CreateQuoteViaApiAsync();
        var migrated = await ColumnAsync();
        await WithDbAsync(async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync("20261230065348_AddOutboxMessages");
            return 0;
        });

        var script = await File.ReadAllTextAsync(ScriptPath());
        for (var run = 0; run < 2; run++)
        {
            await WithDbAsync(db => db.Database.ExecuteSqlRawAsync(script));
            Assert.Equal(migrated, await ColumnAsync());
        }

        // A quote from before the change is still visible.
        Assert.Equal(HttpStatusCode.OK, (await Client.GetAsync($"/api/quotes/{id}")).StatusCode);
    }

    private static string ScriptPath([CallerFilePath] string thisFile = "") =>
        Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "scripts", "sql", "add-quote-is-deleted.sql");
}
