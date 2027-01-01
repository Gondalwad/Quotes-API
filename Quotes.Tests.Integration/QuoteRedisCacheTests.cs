using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Quotes.Tests.Integration.Infrastructure;
using QuotesApi.Models;
using Testcontainers.Redis;

namespace Quotes.Tests.Integration;

// The quote list cache under concurrency, and with Redis as its second level.
[Collection(SqlServerCollection.Name)]
public class QuoteRedisCacheTests : IntegrationTestBase
{
    public QuoteRedisCacheTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    private static async Task<RedisContainer> StartRedisAsync()
    {
        var redis = new RedisBuilder("redis:7-alpine").Build();
        await redis.StartAsync();
        return redis;
    }

    // Another instance of the app, on the same database.
    private HttpClient CreateInstance(RedisContainer redis) => Factory
        .WithWebHostBuilder(b => b.UseSetting("Redis:ConnectionString", redis.GetConnectionString()))
        .CreateClient();

    private Task AddQuoteBehindTheApiAsync() => WithDbAsync(db =>
    {
        db.Quotes.Add(Quote.Create("Other", "Text", "1", QuotesApiFactory.Issuer));
        return db.SaveChangesAsync();
    });

    // Counts the list queries that reach SQL Server.
    private sealed class ListQueryCounter : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
    {
        private readonly string _database;
        private int _count;

        public ListQueryCounter(string database) => _database = database;

        public int Count => Volatile.Read(ref _count);

        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "SqlClientDiagnosticListener")
                listener.Subscribe(this);
        }

        public void OnNext(KeyValuePair<string, object?> e)
        {
            if (e.Key == "Microsoft.Data.SqlClient.WriteCommandBefore" &&
                e.Value!.GetType().GetProperty("Command")!.GetValue(e.Value) is SqlCommand command &&
                command.Connection?.Database == _database &&
                command.CommandText.Contains("OFFSET @Offset"))
            {
                Interlocked.Increment(ref _count);
            }
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }
    }

    [Fact]
    public async Task HundredSimultaneousRequests_ForAnUncachedPage_ReadTheDatabaseOnce()
    {
        await AddQuoteBehindTheApiAsync();
        var counter = new ListQueryCounter(
            await WithDbAsync(db => Task.FromResult(db.Database.GetDbConnection().Database)));
        using var subscription = DiagnosticListener.AllListeners.Subscribe(counter);

        // The table is locked until all requests are waiting, so none of them
        // can be answered from a cache that an earlier one already filled. It
        // takes a schema change: EF Core turns on snapshot reads, which do not
        // wait for ordinary locks.
        Task<string[]> requests = null!;
        await WithDbAsync(db => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE Quotes ADD Blocked int NULL");
            requests = Task.WhenAll(Enumerable.Range(0, 100)
                .Select(_ => Client.GetStringAsync("/api/quotes?page=1&size=10")));
            await Task.Delay(1000);
            Assert.False(requests.IsCompleted);
            await transaction.RollbackAsync();
            return 0;
        }));

        var bodies = await requests;
        Assert.Contains("Other", Assert.Single(bodies.Distinct()));
        Assert.Equal(1, counter.Count);
    }

    [Fact]
    public async Task SecondInstance_ReadsTheListFromRedis()
    {
        await using var redis = await StartRedisAsync();
        await AddQuoteBehindTheApiAsync();
        var first = await CreateInstance(redis).GetStringAsync("/api/quotes");
        await AddQuoteBehindTheApiAsync();

        // Its memory is empty, so the old list can only come from Redis.
        Assert.Equal(first, await CreateInstance(redis).GetStringAsync("/api/quotes"));
    }

    // Only the instance that made the change is certain to see it at once: see
    // the comment at AddHybridCache.
    [Fact]
    public async Task AddedQuote_IsNotHiddenByOldListsInRedis()
    {
        await using var redis = await StartRedisAsync();
        var client = CreateInstance(redis);
        Assert.Equal("[]", await client.GetStringAsync("/api/quotes"));

        client.DefaultRequestHeaders.Authorization = new("Bearer", CreateToken("quotes.write"));
        var created = await client.PostAsync("/api/quotes", new StringContent(
            """{"author":"Mark Twain","text":"Get started."}""", null, "application/json"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        Assert.Contains("Mark Twain", await client.GetStringAsync("/api/quotes"));
    }

    [Fact]
    public async Task WhenRedisStops_TheApiStillReadsAndWrites()
    {
        await using var redis = await StartRedisAsync();
        var client = CreateInstance(redis);
        Assert.Equal("[]", await client.GetStringAsync("/api/quotes"));

        await redis.StopAsync();

        client.DefaultRequestHeaders.Authorization = new("Bearer", CreateToken("quotes.write"));
        var created = await client.PostAsync("/api/quotes", new StringContent(
            """{"author":"Mark Twain","text":"Get started."}""", null, "application/json"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Contains("Mark Twain", await client.GetStringAsync("/api/quotes"));
    }
}
