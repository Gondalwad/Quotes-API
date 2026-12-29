using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Quotes.Tests.Integration.Infrastructure;

namespace Quotes.Tests.Integration;

// What POST /api/auth/register publishes. ServiceBusTests covers the rest.
[Collection(SqlServerCollection.Name)]
public class RegistrationEventTests : IntegrationTestBase
{
    public RegistrationEventTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    private const string Email = "new.user@example.com";

    private Task<HttpResponseMessage> RegisterAsync(string email = Email, string password = "P@ssw0rd!") =>
        Client.PostAsJsonAsync("/api/auth/register", new { email, password });

    [Fact]
    public async Task Register_PublishesOneEvent_ForTheSavedUser()
    {
        var response = await RegisterAsync();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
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
        Assert.Empty(Factory.Events.Published);
    }

    [Fact]
    public async Task Register_StillWorks_WhenPublishingFails()
    {
        Factory.Events.Failure = new TimeoutException("Service Bus is down");

        var response = await RegisterAsync();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, await WithDbAsync(db => db.Users.CountAsync()));
    }
}
