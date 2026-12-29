using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Options;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Services;

namespace QuotesApi.Messaging;

/// <summary>Stores each registration in the RegistrationAudits table.</summary>
public sealed class AuditWorker(
    ServiceBusClient client,
    IOptions<ServiceBusOptions> options,
    IServiceScopeFactory scopeFactory,
    IClock clock,
    ILogger<AuditWorker> logger)
    : UserRegisteredWorker(client, options, scopeFactory, logger)
{
    protected override string SubscriptionName { get; } = options.Value.AuditSubscription;

    protected override Task HandleAsync(
        UserRegistered registered, QuotesDbContext context, CancellationToken cancellationToken)
    {
        // No email address: it is personal data, and UserId is enough.
        context.RegistrationAudits.Add(new RegistrationAudit
        {
            UserId = registered.UserId,
            RegisteredAt = registered.RegisteredAt,
            RecordedAt = clock.UtcNow
        });

        return Task.CompletedTask;
    }
}
