using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Quotes.Tests.Integration.Infrastructure;
using QuotesApi.Messaging;
using QuotesApi.Models;

namespace Quotes.Tests.Integration;

// What POST /api/auth/register saves in the outbox, and what OutboxRelay publishes. ServiceBusTests covers the rest.
[Collection(SqlServerCollection.Name)]
public class RegistrationEventTests : IntegrationTestBase
{
    public RegistrationEventTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    private const string Email = "new.user@example.com";

    private Task<HttpResponseMessage> RegisterAsync(string email = Email, string password = "P@ssw0rd!") =>
        Client.PostAsJsonAsync("/api/auth/register", new { email, password });

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the outbox relay.");
            await Task.Delay(50);
        }
    }

    private Task<int> CountUnsentAsync() =>
        WithDbAsync(db => db.OutboxMessages.CountAsync(m => m.SentAt == null));

    private Task WaitUntilAllSentAsync() =>
        WaitUntilAsync(async () => await CountUnsentAsync() == 0);

    [Fact]
    public async Task Register_PublishesOneEvent_ForTheSavedUser()
    {
        var response = await RegisterAsync();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await WaitUntilAllSentAsync();
        var registered = Assert.Single(Factory.Events.Published);
        Assert.Equal(await WithDbAsync(db => db.Users.Select(u => u.Id).SingleAsync()), registered.UserId);
        Assert.Equal(Email, registered.Email);
        Assert.Equal(Clock.UtcNow, registered.RegisteredAt);
    }

    [Fact]
    public async Task Register_ThatFails_PublishesNothing()
    {
        await SeedUserAsync(Email);

        var duplicate = await RegisterAsync();
        var invalid = await RegisterAsync("other@example.com", "short");

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(0, await WithDbAsync(db => db.OutboxMessages.CountAsync()));
        Assert.Empty(Factory.Events.Published);
    }

    [Fact]
    public async Task Register_StillWorks_WhenPublishingFails_AndTheEventIsRetried()
    {
        Factory.Events.Failure = new TimeoutException("Service Bus is down");

        var response = await RegisterAsync();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, await WithDbAsync(db => db.Users.CountAsync()));
        await WaitUntilAsync(() => Task.FromResult(Factory.Events.FailedAttempts > 0));
        Assert.Equal(1, await CountUnsentAsync());

        Factory.Events.Failure = null;
        await WaitUntilAllSentAsync();
        Assert.Equal(Email, Assert.Single(Factory.Events.Published).Email);
    }

    [Fact]
    public async Task Register_SavesNoUser_WhenTheEventCannotBeSaved()
    {
        await WithDbAsync(db => db.Database.ExecuteSqlAsync($"DROP TABLE OutboxMessages"));

        var response = await RegisterAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(0, await WithDbAsync(db => db.Users.CountAsync()));
    }

    [Fact]
    public async Task AnUnsentEvent_IsPublishedAfterARestart()
    {
        // As if the app stopped between saving and publishing.
        await Factory.Services.GetRequiredService<OutboxRelay>().StopAsync(CancellationToken.None);
        await RegisterAsync();
        Assert.Equal(1, await CountUnsentAsync());

        await using var restarted = await StartSecondAppAsync();

        await WaitUntilAllSentAsync();
        Assert.Equal(Email, Assert.Single(restarted.Events.Published).Email);
    }

    [Fact]
    public async Task TwoRelays_PublishEachEventOnce()
    {
        await using var second = await StartSecondAppAsync();
        await WithDbAsync(db =>
        {
            db.OutboxMessages.AddRange(Enumerable.Range(1, 50).Select(id => new OutboxMessage
            {
                Payload = $$"""{"UserId":{{id}},"Email":"u{{id}}@example.com","RegisteredAt":"2026-12-30T00:00:00Z"}""",
                CreatedAt = Clock.UtcNow
            }));
            return db.SaveChangesAsync();
        });

        Factory.Services.GetRequiredService<OutboxRelay>().Wake();
        second.Services.GetRequiredService<OutboxRelay>().Wake();
        await WaitUntilAllSentAsync();

        Assert.Equal(Enumerable.Range(1, 50), Factory.Events.Published
            .Concat(second.Events.Published).Select(e => e.UserId).Order());
    }

    // Another app instance on the same database.
    private async Task<QuotesApiFactory> StartSecondAppAsync()
    {
        var app = new QuotesApiFactory(
            (await WithDbAsync(db => Task.FromResult(db.Database.GetConnectionString())))!);
        _ = app.Services; // boots the host
        return app;
    }
}
