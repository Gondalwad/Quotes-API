using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Quotes.Tests.Integration.Infrastructure;
using QuotesApi.Models;
using QuotesApi.Services;

namespace Quotes.Tests.Integration;

// Input limits, hidden owner data, refresh token cleanup and the
// collection owner index.
[Collection(SqlServerCollection.Name)]
public class HardeningTests : IntegrationTestBase
{
    public HardeningTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    private const string Email = "new.user@example.com";

    private Task<HttpResponseMessage> PostAuthAsync(string action, string password) =>
        Client.PostAsJsonAsync($"/api/auth/{action}", new { email = Email, password });

    // ---------- passwords ----------

    [Fact]
    public async Task Register_PasswordOf72Bytes_IsAccepted_AndSpecialCharactersWork()
    {
        var password = "<'%;\"{}>" + new string('a', 64);

        Assert.Equal(HttpStatusCode.Created, (await PostAuthAsync("register", password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAuthAsync("login", password)).StatusCode);
    }

    [Theory]
    [InlineData("a", 73)]
    [InlineData("é", 37)] // 37 characters, but 74 bytes
    public async Task Register_PasswordOver72Bytes_Returns400(string character, int count)
    {
        var password = string.Concat(Enumerable.Repeat(character, count));

        var response = await PostAuthAsync("register", password);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Password must be at most 72 bytes long.",
            await response.Content.ReadFromJsonAsync<string>());
        Assert.Equal(0, await WithDbAsync(db => db.Users.CountAsync()));
    }

    [Fact]
    public async Task Login_ExistingAccountWithALongPassword_StillWorks()
    {
        var password = new string('a', 90);
        await SeedUserAsync(Email, password);

        Assert.Equal(HttpStatusCode.OK, (await PostAuthAsync("login", password)).StatusCode);
    }

    [Fact]
    public async Task Login_UnknownEmail_Returns401()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAuthAsync("login", "P@ssw0rd!")).StatusCode);
    }

    // ---------- quotes ----------

    [Fact]
    public async Task CreateQuote_WithInvalidInput_Returns400_AndSavesNothing()
    {
        using var client = CreateAuthorizedClient("quotes.write");

        // 101 characters used to reach the nvarchar(100) column and fail with a 500.
        foreach (var author in new[] { new string('a', 101), "<script>" })
        {
            var response = await client.PostAsJsonAsync("/api/quotes", new { author, text = "Text" });

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>();
            Assert.Equal(["author"], problem!.Errors.Keys);
        }

        Assert.Equal(0, await WithDbAsync(db => db.Quotes.CountAsync()));
    }

    [Fact]
    public async Task PostAndGetById_DoNotExposeTheOwner()
    {
        using var client = CreateAuthorizedClient("quotes.write");
        var created = await ReadJsonAsync(await client.PostAsJsonAsync(
            "/api/quotes", new { author = "O'Brien", text = "Text" }));
        var byId = await ReadJsonAsync(
            await Client.GetAsync($"/api/quotes/{created.GetProperty("id").GetInt32()}"));

        foreach (JsonElement quote in new[] { created, byId })
        {
            Assert.Equal(new[] { "author", "createdAt", "id", "text" },
                quote.EnumerateObject().Select(p => p.Name).Order());
        }
    }

    [Fact]
    public async Task CreateCollection_WithSpecialCharactersInName_Returns400()
    {
        using var client = CreateAuthorizedClient("collections.write");

        var response = await client.PostAsJsonAsync("/api/collections", new { name = "<b>Mine</b>" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---------- refresh token cleanup ----------

    [Fact]
    public async Task RefreshTokenCleanup_DeletesOnlyTokensPastTheRetentionPeriod()
    {
        var userId = await SeedUserAsync();
        var cutoff = Clock.UtcNow.UtcDateTime - RefreshTokenCleanup.Retention;
        await WithDbAsync(db =>
        {
            foreach (var (token, expiresAt) in new[]
                     {
                         ("old", cutoff.AddMinutes(-1)),
                         ("recently-expired", cutoff.AddMinutes(1)),
                         ("active", Clock.UtcNow.UtcDateTime.AddDays(7))
                     })
            {
                db.RefreshTokens.Add(new RefreshToken
                {
                    Token = token, UserId = userId, ExpiresAt = expiresAt, FamilyId = Guid.NewGuid()
                });
            }
            return db.SaveChangesAsync();
        });

        using var scope = Factory.Services.CreateScope();
        var deleted = await scope.ServiceProvider.GetRequiredService<RefreshTokenCleanup>()
            .DeleteExpiredAsync(CancellationToken.None);

        Assert.Equal(1, deleted);
        Assert.Equal(new[] { "active", "recently-expired" }, await WithDbAsync(db =>
            db.RefreshTokens.Select(t => t.Token).OrderBy(t => t).ToListAsync()));
    }

    // ---------- index script for Azure SQL ----------

    private Task<List<string>> OwnerSchemaAsync() =>
        WithDbAsync(db => db.Database.SqlQueryRaw<string>(
            """
            SELECT CONCAT(c.name, ':', c.max_length, ':', c.collation_name, ':', c.is_nullable,
                          ':', i.name, ':', ic.key_ordinal) AS [Value]
            FROM sys.columns c
            LEFT JOIN sys.index_columns ic ON ic.object_id = c.object_id AND ic.column_id = c.column_id
            LEFT JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
            WHERE c.object_id = OBJECT_ID('dbo.Collections') AND c.name LIKE 'Owner%'
            """).ToListAsync());

    [Fact]
    public async Task OwnerIndexScript_GivesTheSameSchemaAsTheMigration_AndCanRunTwice()
    {
        var migrated = (await OwnerSchemaAsync()).Order().ToList();
        Assert.All(migrated, column => Assert.Contains("IX_Collections_OwnerId_OwnerIssuer", column));

        await WithDbAsync(async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync("20261222124650_AddQuoteCreatedAt");
            return 0;
        });
        Assert.NotEqual(migrated, (await OwnerSchemaAsync()).Order());

        var script = await File.ReadAllTextAsync(ScriptPath());
        for (var run = 0; run < 2; run++)
        {
            await WithDbAsync(db => db.Database.ExecuteSqlRawAsync(script));
            Assert.Equal(migrated, (await OwnerSchemaAsync()).Order());
        }
    }

    private static string ScriptPath([CallerFilePath] string thisFile = "") =>
        Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "scripts", "sql", "add-collection-owner-index.sql");
}
