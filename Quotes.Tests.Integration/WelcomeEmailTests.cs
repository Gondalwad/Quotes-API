using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Quotes.Tests.Integration.Infrastructure;
using QuotesApi.Emailer;

namespace Quotes.Tests.Integration;

// The welcome email, from POST /api/auth/register to the email sender.
[Collection(SqlServerCollection.Name)]
public class WelcomeEmailTests : IntegrationTestBase
{
    public WelcomeEmailTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    private const string Email = "new.user@example.com";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private Task<HttpResponseMessage> RegisterAsync(string email = Email, string password = "P@ssw0rd!") =>
        Client.PostAsJsonAsync("/api/auth/register", new { email, password });

    // Stopping the worker drains the queue, so afterwards every email that
    // was going to be sent has been sent. No sleeping or polling needed.
    private Task StopWorkerAsync() =>
        Factory.Services.GetServices<IHostedService>().OfType<EmailWorker>().Single()
            .StopAsync(CancellationToken.None);

    [Fact]
    public async Task Register_SendsOneWelcomeEmail_ToTheNewUser()
    {
        var response = await RegisterAsync();
        await StopWorkerAsync();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var email = Assert.Single(Factory.Emails.Sent);
        Assert.Equal(Email, email.To);
        Assert.Equal("Welcome to Quotes", email.Subject);
        Assert.DoesNotContain("P@ssw0rd!", email.Html + email.Text);
    }

    [Fact]
    public async Task Register_ThatFails_SendsNoEmail()
    {
        await SeedUserAsync(Email);

        var duplicate = await RegisterAsync();
        var invalid = await RegisterAsync("other@example.com", "short");
        await StopWorkerAsync();

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Empty(Factory.Emails.Sent);
    }

    [Fact]
    public async Task Register_DoesNotWaitForTheEmail()
    {
        var release = new TaskCompletionSource();
        Factory.Emails.BeforeSend = _ => release.Task;

        // The email cannot finish yet, but the response arrives anyway.
        var response = await RegisterAsync().WaitAsync(Patience);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Empty(Factory.Emails.Sent);

        release.SetResult();
        await StopWorkerAsync();
        Assert.Single(Factory.Emails.Sent);
    }

    [Fact]
    public async Task Register_StillWorks_WhenTheQueueIsClosed()
    {
        await StopWorkerAsync();

        var response = await RegisterAsync();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, await WithDbAsync(db => db.Users.CountAsync()));
        Assert.Empty(Factory.Emails.Sent);
    }
}
