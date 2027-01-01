using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Quotes.Tests.Integration.Infrastructure;

namespace Quotes.Tests.Integration;

// A real outage: the test takes its own database offline and back.
[Collection(SqlServerCollection.Name)]
public class DatabaseOutageTests : IntegrationTestBase
{
    public DatabaseOutageTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    [Fact]
    public async Task ShortOutage_IsHiddenFromCallers()
    {
        await CreateQuoteViaApiAsync(author: "Ada");
        await SetDatabaseAsync("OFFLINE WITH ROLLBACK IMMEDIATE");

        // Dapper, an EF Core query, and a transaction of our own.
        var list = Client.GetAsync("/api/quotes");
        var single = Client.GetAsync("/api/quotes/1");
        var register = Client.PostAsJsonAsync("/api/auth/register",
            new { email = "new.user@example.com", password = "P@ssw0rd!" });
        await Task.Delay(1500);
        Assert.False(list.IsCompleted || single.IsCompleted || register.IsCompleted);

        await SetDatabaseAsync("ONLINE");

        Assert.Contains("Ada", await (await list).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await single).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await register).StatusCode);
        Assert.Equal(1, await WithDbAsync(db => db.Users.CountAsync()));
        Assert.Equal(1, await WithDbAsync(db => db.OutboxMessages.CountAsync()));
    }

    [Fact]
    public async Task LongOutage_Returns503_ThenTheApiRecovers()
    {
        await CreateQuoteViaApiAsync();
        await SetDatabaseAsync("OFFLINE WITH ROLLBACK IMMEDIATE");

        var failed = await Client.GetAsync("/api/quotes/1");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.NotNull(failed.Headers.RetryAfter);

        await SetDatabaseAsync("ONLINE");
        Assert.Equal(HttpStatusCode.OK, (await Client.GetAsync("/api/quotes/1")).StatusCode);
    }

    private async Task SetDatabaseAsync(string state)
    {
        var app = new SqlConnectionStringBuilder(
            await WithDbAsync(db => Task.FromResult(db.Database.GetConnectionString())));
        var database = app.InitialCatalog;
        app.InitialCatalog = "master";

        await using var connection = new SqlConnection(app.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand($"ALTER DATABASE [{database}] SET {state}", connection);
        await command.ExecuteNonQueryAsync();

        // The pooled connections were cut off; the app should open new ones.
        SqlConnection.ClearAllPools();
    }
}
