using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Quotes.Tests.Integration.Infrastructure;

namespace Quotes.Tests.Integration;

public class DatabaseTests : IntegrationTestBase
{
    [Fact]
    public async Task Startup_AppliesAllEfMigrations()
    {
        var (all, applied, pending) = await WithDbAsync(async db => (
            db.Database.GetMigrations().ToList(),
            (await db.Database.GetAppliedMigrationsAsync()).ToList(),
            (await db.Database.GetPendingMigrationsAsync()).ToList()));

        Assert.NotEmpty(all);
        Assert.Equal(all, applied);
        Assert.Empty(pending);
    }

    [Fact]
    public async Task Startup_UsesInMemorySqlite_NotTheRealDatabaseFile()
    {
        var connectionString = await WithDbAsync(db =>
            Task.FromResult(db.Database.GetConnectionString()));

        Assert.Contains(":memory:", connectionString);
    }

    [Fact]
    public async Task EachTest_StartsWithAnEmptyDatabase()
    {
        // Other tests in this assembly create users and quotes. If any state
        // leaked between tests, these counts would not be zero.
        var (users, quotes, collections, tokens) = await WithDbAsync(async db => (
            await db.Users.CountAsync(),
            await db.Quotes.CountAsync(),
            await db.Collections.CountAsync(),
            await db.RefreshTokens.CountAsync()));

        Assert.Equal(0, users);
        Assert.Equal(0, quotes);
        Assert.Equal(0, collections);
        Assert.Equal(0, tokens);

        var response = await Client.GetAsync("/api/quotes");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, body.GetArrayLength());
    }
}
