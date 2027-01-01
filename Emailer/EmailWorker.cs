using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Options;
using QuotesApi.Data;
using QuotesApi.Emailer.Html;
using QuotesApi.Emailer.Html.Bodies;
using QuotesApi.Messaging;

namespace QuotesApi.Emailer;

/// <summary>
/// Sends the welcome email for each registration. If the app crashes after
/// sending but before saving the idempotency record, that one email is sent
/// again: an email and a database cannot share a transaction.
/// </summary>
public sealed class EmailWorker(
    ServiceBusClient client,
    IOptions<ServiceBusOptions> options,
    IServiceScopeFactory scopeFactory,
    IEmailSender sender,
    IOptions<EmailOptions> emailOptions,
    ILogger<EmailWorker> logger)
    : UserRegisteredWorker(client, options, scopeFactory, logger)
{
    // Includes retries. Below the 30 seconds that a duplicate waits for this
    // transaction.
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(20);

    protected override string SubscriptionName { get; } = options.Value.EmailSubscription;

    protected override async Task HandleAsync(
        UserRegistered registered, QuotesDbContext context, CancellationToken cancellationToken)
    {
        var welcome = EmailTemplate.Build(
            registered.Email,
            new AccountCreatedBody(registered.Email, emailOptions.Value.AppUrl));

        using var timeout = CancellationTokenSource
            .CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SendTimeout);

        await sender.SendAsync(welcome, timeout.Token);
    }
}
