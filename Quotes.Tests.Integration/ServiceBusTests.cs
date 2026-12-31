using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Azure.Messaging.ServiceBus;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Quotes.Tests.Integration.Infrastructure;
using QuotesApi.Data;
using QuotesApi.Emailer;
using QuotesApi.Messaging;

namespace Quotes.Tests.Integration;

// The real publisher and workers against the Service Bus emulator.
[Collection(ServiceBusCollection.Name)]
public class ServiceBusTests : IAsyncLifetime
{
    private const string EmailSubscription = "email-notification";
    private const string AuditSubscription = "audit-events";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    // Longer than the 60-second message lock (LockDuration in ServiceBusFixture).
    private static readonly TimeSpan LockPatience = TimeSpan.FromSeconds(90);

    private readonly ServiceBusFixture _fixture;
    private readonly string _topic;
    private readonly string _database;
    private readonly ServiceBusClient _bus;
    private readonly List<QuotesApiFactory> _apps = [];

    public ServiceBusTests(ServiceBusFixture fixture)
    {
        _fixture = fixture;
        _topic = fixture.TakeTopic();
        _database = fixture.CreateDatabaseConnectionString();
        _bus = new ServiceBusClient(fixture.ConnectionString);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_apps.Count > 0) await _apps[0].DropDatabaseAsync();
        foreach (var app in _apps) await app.DisposeAsync();
        await _bus.DisposeAsync();
    }

    // Another call starts another instance on the same topic and database.
    private QuotesApiFactory StartApp(string shutdownTimeout = "00:00:10")
    {
        var app = new QuotesApiFactory(_database, new Dictionary<string, string?>
        {
            ["ServiceBus:ConnectionString"] = _fixture.ConnectionString,
            ["ServiceBus:TopicName"] = _topic,
            ["ServiceBus:RetryDelay"] = "00:00:00",
            ["ServiceBus:ShutdownTimeout"] = shutdownTimeout
        });
        _apps.Add(app);
        _ = app.Services; // boots the host
        return app;
    }

    private static UserRegistered Event(int userId) =>
        new(userId, $"user{userId}@example.com", DateTimeOffset.UtcNow);

    private async Task SendAsync(params ServiceBusMessage[] messages)
    {
        await using var sender = _bus.CreateSender(_topic);
        await sender.SendMessagesAsync(messages);
    }

    // Peeking also shows messages that a consumer has locked.
    private async Task<IReadOnlyList<ServiceBusReceivedMessage>> PeekAsync(
        string subscription, SubQueue queue = SubQueue.None)
    {
        await using var receiver = _bus.CreateReceiver(
            _topic, subscription, new ServiceBusReceiverOptions { SubQueue = queue });
        return await receiver.PeekMessagesAsync(100);
    }

    private static async Task WaitUntilAsync(
        Func<Task<bool>> condition, TimeSpan? patience = null)
    {
        var clock = Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(clock.Elapsed < (patience ?? Patience), "Timed out waiting for the workers.");
            await Task.Delay(100);
        }
    }

    private Task WaitUntilEmptyAsync(string subscription) =>
        WaitUntilAsync(async () => (await PeekAsync(subscription)).Count == 0);

    private async Task<ServiceBusReceivedMessage> WaitForDeadLetterAsync(string subscription)
    {
        await WaitUntilAsync(async () =>
            (await PeekAsync(subscription, SubQueue.DeadLetter)).Count > 0);
        return Assert.Single(await PeekAsync(subscription, SubQueue.DeadLetter));
    }

    private static async Task<List<int>> AuditedUsersAsync(QuotesApiFactory app)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<QuotesDbContext>()
            .RegistrationAudits.Select(a => a.UserId).OrderBy(id => id).ToListAsync();
    }

    private static T Worker<T>(QuotesApiFactory app) =>
        app.Services.GetServices<IHostedService>().OfType<T>().Single();

    [Fact]
    public async Task Register_ReachesBothSubscriptions()
    {
        var app = StartApp();
        using var client = app.CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/register",
            new { email = "new.user@example.com", password = "P@ssw0rd!" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        await WaitUntilAsync(async () => (await AuditedUsersAsync(app)).Count == 1);
        await WaitUntilEmptyAsync(EmailSubscription);
        var email = Assert.Single(app.Emails.Sent);
        Assert.Equal("new.user@example.com", email.To);
        Assert.Equal("Welcome to Quotes", email.Subject);
        Assert.DoesNotContain("P@ssw0rd!", email.Html + email.Text);
    }

    [Fact]
    public async Task Duplicates_WithTheSameMessageId_AreHandledOnce()
    {
        var app = StartApp();
        // Slow enough that the consumers hold duplicates at the same time.
        app.Emails.BeforeSend = token => Task.Delay(500, token);

        await SendAsync(Event(1).ToMessage(), Event(1).ToMessage(), Event(1).ToMessage());
        await WaitUntilAsync(async () => (await AuditedUsersAsync(app)).Count > 0);
        await WaitUntilAsync(() => Task.FromResult(!app.Emails.Sent.IsEmpty));
        await WaitUntilEmptyAsync(EmailSubscription);
        await WaitUntilEmptyAsync(AuditSubscription);

        Assert.Single(app.Emails.Sent);
        Assert.Equal([1], await AuditedUsersAsync(app));
        Assert.Empty(await PeekAsync(EmailSubscription, SubQueue.DeadLetter));
    }

    [Fact]
    public async Task TwoInstances_CompeteForMessages_AndHandleEachOnce()
    {
        var first = StartApp();
        var second = StartApp();

        // No email finishes until both instances are holding a message.
        var holding = new CountdownEvent(2);
        var bothHold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        foreach (var app in new[] { first, second })
        {
            var signalled = 0;
            app.Emails.BeforeSend = token =>
            {
                if (Interlocked.Exchange(ref signalled, 1) == 0 && holding.Signal())
                    bothHold.SetResult();
                return bothHold.Task.WaitAsync(token);
            };
        }

        await SendAsync(Enumerable.Range(1, 20).Select(i => Event(i).ToMessage()).ToArray());
        await WaitUntilAsync(() => Task.FromResult(
            first.Emails.Sent.Count + second.Emails.Sent.Count >= 20));
        await WaitUntilEmptyAsync(EmailSubscription);
        await WaitUntilEmptyAsync(AuditSubscription);

        Assert.NotEmpty(first.Emails.Sent);
        Assert.NotEmpty(second.Emails.Sent);
        Assert.Equal(20, first.Emails.Sent.Concat(second.Emails.Sent)
            .Select(e => e.To).Distinct().Count());
        Assert.Equal(20, first.Emails.Sent.Count + second.Emails.Sent.Count);
        Assert.Equal(Enumerable.Range(1, 20), await AuditedUsersAsync(first));
    }

    [Fact]
    public async Task AnUnreadableMessage_LandsInTheDeadLetterQueue_AndTheNextIsHandled()
    {
        var app = StartApp();

        await SendAsync(
            new ServiceBusMessage("this is not a UserRegistered event") { MessageId = "poison-1" },
            Event(2).ToMessage());

        foreach (var subscription in new[] { EmailSubscription, AuditSubscription })
        {
            var dead = await WaitForDeadLetterAsync(subscription);
            Assert.Equal("poison-1", dead.MessageId);
            Assert.Equal(UserRegisteredWorker.InvalidMessageReason, dead.DeadLetterReason);
        }

        await WaitUntilAsync(async () => (await AuditedUsersAsync(app)).Count == 1);
        await WaitUntilAsync(() => Task.FromResult(app.Emails.Sent.Count == 1));
    }

    [Fact]
    public async Task AMessageThatAlwaysFails_LandsInTheDeadLetterQueue_ForThatSubscriptionOnly()
    {
        var app = StartApp();
        var attempts = 0;
        app.Emails.BeforeSend = _ =>
        {
            Interlocked.Increment(ref attempts);
            throw new InvalidOperationException("rejected");
        };

        await SendAsync(Event(3).ToMessage());

        var dead = await WaitForDeadLetterAsync(EmailSubscription);
        Assert.Equal("user-registered-3", dead.MessageId);
        Assert.Equal("MaxDeliveryCountExceeded", dead.DeadLetterReason);
        Assert.Equal(ServiceBusFixture.MaxDeliveryCount, attempts);
        await WaitUntilAsync(async () => (await AuditedUsersAsync(app)).Count == 1);
        Assert.Empty(await PeekAsync(AuditSubscription, SubQueue.DeadLetter));
    }

    [Fact]
    public async Task ATemporaryFailure_IsRetried()
    {
        var app = StartApp();
        var attempts = 0;
        app.Emails.BeforeSend = _ => Interlocked.Increment(ref attempts) == 1
            ? throw new InvalidOperationException("try later")
            : Task.CompletedTask;

        await SendAsync(Event(4).ToMessage());
        await WaitUntilAsync(() => Task.FromResult(!app.Emails.Sent.IsEmpty));
        await WaitUntilEmptyAsync(EmailSubscription);

        Assert.Equal(2, attempts);
        Assert.Single(app.Emails.Sent);
    }

    [Fact]
    public async Task Shutdown_FinishesTheCurrentMessage()
    {
        var app = StartApp();
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        app.Emails.BeforeSend = token =>
        {
            started.TrySetResult();
            return release.Task.WaitAsync(token);
        };
        await SendAsync(Event(5).ToMessage());
        await started.Task.WaitAsync(Patience);

        var stopping = Worker<EmailWorker>(app).StopAsync(CancellationToken.None);
        await Task.Delay(300);
        Assert.False(stopping.IsCompleted);

        release.SetResult();
        await stopping.WaitAsync(Patience);
        Assert.Single(app.Emails.Sent);
        Assert.Empty(await PeekAsync(EmailSubscription));
    }

    [Fact]
    public async Task Shutdown_ThatRunsOutOfTime_LeavesTheMessageForAnotherInstance()
    {
        var app = StartApp(shutdownTimeout: "00:00:00.100");
        var started = new TaskCompletionSource();
        app.Emails.BeforeSend = token =>
        {
            started.TrySetResult();
            return Task.Delay(Timeout.Infinite, token);
        };
        await SendAsync(Event(6).ToMessage());
        await started.Task.WaitAsync(Patience);

        await Worker<EmailWorker>(app).StopAsync(CancellationToken.None).WaitAsync(Patience);
        Assert.Empty(app.Emails.Sent);
        Assert.Single(await PeekAsync(EmailSubscription));

        var next = StartApp();
        // A consumer that was closing may still hold the lock. Peeking does not show that.
        await WaitUntilAsync(() => Task.FromResult(!next.Emails.Sent.IsEmpty), LockPatience);
        Assert.Equal("user6@example.com", Assert.Single(next.Emails.Sent).To);
    }
}
