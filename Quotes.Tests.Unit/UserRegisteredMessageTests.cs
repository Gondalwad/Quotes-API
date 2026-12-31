using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using QuotesApi.Emailer;
using QuotesApi.Messaging;
using QuotesApi.Services;

namespace Quotes.Tests.Unit;

public class UserRegisteredMessageTests
{
    private static readonly UserRegistered Event =
        new(7, "user@example.com", new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero));

    [Fact]
    public void TheMessageId_IsTheSame_WhenAnEventIsPublishedTwice()
    {
        var later = Event with { RegisteredAt = Event.RegisteredAt.AddMinutes(1) };

        Assert.Equal("user-registered-7", Event.ToMessage().MessageId);
        Assert.Equal(Event.ToMessage().MessageId, later.ToMessage().MessageId);
    }

    [Fact]
    public void AMessage_CanBeReadBack() =>
        Assert.Equal(Event, UserRegistered.TryParse(Event.ToMessage().Body));

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"UserId":7}""")]
    [InlineData("""{"UserId":0,"Email":"user@example.com"}""")]
    [InlineData("""{"UserId":"seven","Email":"user@example.com"}""")]
    public void AnUnusableBody_IsNotAnEvent(string body) =>
        Assert.Null(UserRegistered.TryParse(BinaryData.FromString(body)));

    [Theory]
    [InlineData("not json", "id-1")]
    [InlineData("""{"UserId":7,"Email":"user@example.com"}""", "")]
    public async Task APoisonMessage_IsDeadLetteredAtOnce_WithoutTouchingTheDatabase(
        string body, string messageId)
    {
        var scopes = Substitute.For<IServiceScopeFactory>();
        var receiver = Substitute.For<ServiceBusReceiver>();
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(
            BinaryData.FromString(body), messageId);
        using var worker = new AuditWorker(
            Substitute.For<ServiceBusClient>(),
            Microsoft.Extensions.Options.Options.Create(new ServiceBusOptions()),
            scopes, Substitute.For<IClock>(), NullLogger<AuditWorker>.Instance);

        await worker.ProcessAsync(
            new ProcessMessageEventArgs(message, receiver, CancellationToken.None));

        await receiver.Received(1).DeadLetterMessageAsync(
            message, UserRegisteredWorker.InvalidMessageReason,
            Arg.Any<string>(), Arg.Any<CancellationToken>());
        await receiver.DidNotReceiveWithAnyArgs().CompleteMessageAsync(default!, default);
        scopes.DidNotReceiveWithAnyArgs().CreateScope();
    }

    [Fact]
    public async Task Publish_StopsWaitingOnTime_ButKeepsSending()
    {
        var sent = new TaskCompletionSource();
        var sender = Substitute.For<ServiceBusSender>();
        sender.SendMessageAsync(default!, default).ReturnsForAnyArgs(sent.Task);
        var client = Substitute.For<ServiceBusClient>();
        client.CreateSender("user-registered").Returns(sender);
        var publisher = new UserRegisteredPublisher(
            client, Microsoft.Extensions.Options.Options.Create(new ServiceBusOptions()),
            NullLogger<UserRegisteredPublisher>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            publisher.PublishAsync(Event, timeout.Token).WaitAsync(TimeSpan.FromSeconds(10)));

        await sender.Received(1).SendMessageAsync(
            Arg.Is<ServiceBusMessage>(m => m.MessageId == Event.MessageId),
            CancellationToken.None);
    }

    [Theory]
    [InlineData("FullyQualifiedNamespace=a.servicebus.windows.net;ConnectionString=x")]
    [InlineData("FullyQualifiedNamespace=https://a.servicebus.windows.net")]
    [InlineData("FullyQualifiedNamespace=no-domain")]
    [InlineData("ConsumersPerSubscription=0")]
    [InlineData("RetryDelay=00:01:00")]
    [InlineData("ShutdownTimeout=00:00:13")]
    public void WrongSettings_AreRejected(string settings)
    {
        using var services = CreateServices(settings);

        Assert.Throws<OptionsValidationException>(
            () => services.GetRequiredService<IOptions<ServiceBusOptions>>().Value);
    }

    [Fact]
    public async Task WithoutSettings_NothingIsPublishedOrConsumed()
    {
        await using var services = CreateServices("");

        var publisher = services.GetRequiredService<IUserRegisteredPublisher>();
        await publisher.PublishAsync(Event, CancellationToken.None);

        Assert.IsType<NullUserRegisteredPublisher>(publisher);
        // The relay still runs, so that events do not pile up unsent.
        Assert.IsType<OutboxRelay>(Assert.Single(services.GetServices<IHostedService>()));
    }

    [Fact]
    public async Task WithANamespace_TheManagedIdentityClientIsUsed()
    {
        await using var services = CreateServices(
            "FullyQualifiedNamespace=a.servicebus.windows.net");

        Assert.IsType<UserRegisteredPublisher>(
            services.GetRequiredService<IUserRegisteredPublisher>());
        Assert.Equal("a.servicebus.windows.net",
            services.GetRequiredService<ServiceBusClient>().FullyQualifiedNamespace);
    }

    [Fact]
    public async Task NullEmailSender_DoesNothing() =>
        await new NullEmailSender(NullLogger<NullEmailSender>.Instance).SendAsync(
            new EmailMessage("user@example.com", "ignored", "<p>Hi</p>", "Hi"),
            CancellationToken.None);

    private static ServiceProvider CreateServices(string settings) =>
        new ServiceCollection()
            .AddLogging()
            .AddMessaging(new ConfigurationBuilder()
                .AddInMemoryCollection(settings
                    .Split(';', StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Split('=', 2))
                    .ToDictionary(p => $"ServiceBus:{p[0]}", p => (string?)p[1]))
                .Build())
            .BuildServiceProvider();
}
