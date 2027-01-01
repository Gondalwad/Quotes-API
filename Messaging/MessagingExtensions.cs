using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Options;
using QuotesApi.Emailer;

namespace QuotesApi.Messaging;

public static class MessagingExtensions
{
    public static IServiceCollection AddMessaging(
        this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(ServiceBusOptions.SectionName);

        services.AddOptions<ServiceBusOptions>()
            .Bind(section)
            .Validate(o => o.HasOneConnection,
                "ServiceBus: set FullyQualifiedNamespace or ConnectionString, not both.")
            .Validate(o => o.HasValidNamespace,
                "ServiceBus:FullyQualifiedNamespace must be a host name such as " +
                "my-namespace.servicebus.windows.net.")
            .Validate(o => o.HasValidLimits,
                "ServiceBus: ConsumersPerSubscription must be 1 to 20, RetryDelay 0 to " +
                "30 seconds and ShutdownTimeout 0 to 12 seconds.")
            .ValidateOnStart();

        // One instance for both uses: /register wakes the relay that is running.
        services.AddSingleton<OutboxRelay>();
        services.AddHostedService(s => s.GetRequiredService<OutboxRelay>());

        // Without Service Bus the API still works; events are only logged.
        if (!(section.Get<ServiceBusOptions>() ?? new()).IsEnabled)
        {
            services.AddSingleton<IUserRegisteredPublisher, NullUserRegisteredPublisher>();
            return services;
        }

        services.AddSingleton(CreateClient);
        services.AddSingleton<IUserRegisteredPublisher, UserRegisteredPublisher>();
        services.AddHostedService<EmailWorker>();
        services.AddHostedService<AuditWorker>();

        return services;
    }

    private static ServiceBusClient CreateClient(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<ServiceBusOptions>>().Value;

        var clientOptions = new ServiceBusClientOptions
        {
            RetryOptions = new ServiceBusRetryOptions
            {
                Mode = ServiceBusRetryMode.Exponential,
                MaxRetries = 3,
                // The default of 60 seconds would use up OutboxRelay's whole
                // PublishTimeout in one attempt.
                TryTimeout = TimeSpan.FromSeconds(20)
            }
        };

        // The managed identity in Azure, or your "az login" locally.
        return options.ConnectionString.Length > 0
            ? new ServiceBusClient(options.ConnectionString, clientOptions)
            : new ServiceBusClient(
                options.FullyQualifiedNamespace, new DefaultAzureCredential(), clientOptions);
    }
}
