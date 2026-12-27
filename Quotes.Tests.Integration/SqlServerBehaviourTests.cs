using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Quotes.Tests.Integration.Infrastructure;
using QuotesApi.Models;

namespace Quotes.Tests.Integration;

/// <summary>
/// Behaviour that differs between SQLite and SQL Server. In-memory SQLite
/// tests would pass/fail differently here; these pin down what the API
/// actually does on SQL Server.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class SqlServerBehaviourTests : IntegrationTestBase
{
    public SqlServerBehaviourTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    // ---------- Collation ----------

    [Fact]
    public async Task Collation_LoginEmailLookup_IsCaseInsensitive()
    {
        // SQL Server's default collation (SQL_Latin1_General_CP1_CI_AS) is
        // case-insensitive; SQLite's '=' is case-sensitive. Same LINQ query,
        // different result.
        await SeedUserAsync("user@example.com", "P@ssw0rd!");

        var response = await Client.PostAsJsonAsync(
            "/api/auth/login",
            new { email = "USER@Example.com", password = "P@ssw0rd!" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Collation_UniqueEmailIndex_RejectsCaseVariantDuplicates()
    {
        await SeedUserAsync("user@example.com");

        await Assert.ThrowsAsync<DbUpdateException>(
            () => SeedUserAsync("USER@example.com"));
    }

    // ---------- Datetime precision ----------

    [Fact]
    public async Task DatetimePrecision_RefreshTokenExpiry_RoundTripsToTheTick()
    {
        // datetime2(7) keeps 100ns ticks. (Legacy 'datetime' would round to
        // ~3ms and break exact comparisons like the refresh-token checks.)
        var userId = await SeedUserAsync();
        var expiresAt = new DateTime(2026, 12, 9, 10, 30, 15, DateTimeKind.Utc)
            .AddTicks(1_234_567);

        await WithDbAsync(async db =>
        {
            db.RefreshTokens.Add(new RefreshToken
            {
                Token = "precision-test",
                UserId = userId,
                FamilyId = Guid.NewGuid(),
                ExpiresAt = expiresAt
            });
            return await db.SaveChangesAsync();
        });

        var stored = await WithDbAsync(db =>
            db.RefreshTokens.Select(t => t.ExpiresAt).SingleAsync());

        Assert.Equal(expiresAt.Ticks, stored.Ticks);
    }

    // ---------- Transaction isolation / concurrency ----------

    [Fact]
    public async Task ConcurrentRefresh_SameToken_ExactlyOneSucceeds()
    {
        // Two requests race to rotate the same refresh token. Under SQL
        // Server's READ COMMITTED locking, the conditional ExecuteUpdate in
        // the refresh endpoint must let exactly one replace it. The other
        // falls within the grace period, as when two tabs reload together,
        // so both stay signed in. (In-memory SQLite on one shared
        // connection can't exercise this.)
        await SeedUserAsync("user@example.com", "P@ssw0rd!");
        var login = await Client.PostAsJsonAsync(
            "/api/auth/login",
            new { email = "user@example.com", password = "P@ssw0rd!" });
        var refreshToken = ReadRefreshToken(login);

        using var clientA = Factory.CreateClient();
        using var clientB = Factory.CreateClient();

        var results = await Task.WhenAll(
            PostWithRefreshCookieAsync(clientA, "refresh", refreshToken),
            PostWithRefreshCookieAsync(clientB, "refresh", refreshToken));

        Assert.All(results, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));

        // Two different new tokens, but the old one was replaced only once.
        var newTokens = results.Select(ReadRefreshToken).ToList();
        Assert.NotEqual(newTokens[0], newTokens[1]);
        Assert.Equal(1, await WithDbAsync(db =>
            db.RefreshTokens.CountAsync(t => t.ReplacedByToken != null)));
    }
}
