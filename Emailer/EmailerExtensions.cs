using Azure;
using Azure.Communication.Email;
using Azure.Identity;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using Polly.Registry;
using Polly.Retry;
using Polly.Timeout;

namespace QuotesApi.Emailer;

public static class EmailerExtensions
{
    public const string AcsPipeline = "acs-email";

    public static IServiceCollection AddEmailer(
        this IServiceCollection services, IConfiguration configuration)
    {
        // Wrong settings fail at startup, not when the first user registers.
        services.AddOptions<EmailOptions>()
            .Bind(configuration.GetSection(EmailOptions.SectionName))
            .Validate(o => o.HasValidSender,
                "Email:SenderAddress must be an email address.")
            .Validate(o => o.HasValidServer,
                "Email: Acs needs an https AcsEndpoint; Smtp needs SmtpHost and SmtpPort.")
            .Validate(o => o.HasValidAppUrl,
                "Email:AppUrl must be empty or an http(s) address.")
            .ValidateOnStart();

        // From the outside in. EmailWorker's SendTimeout limits the total.
        services.AddResiliencePipeline(AcsPipeline, builder => builder
            .AddConcurrencyLimiter(permitLimit: 4, queueLimit: 20)
            .AddRetry(new RetryStrategyOptions
            {
                // Sending is not idempotent. Only 429 proves that the email
                // was not sent; after a timeout or a 500 it may have been.
                ShouldHandle = new PredicateBuilder()
                    .Handle<RequestFailedException>(e => e.Status == 429),
                MaxRetryAttempts = 2,
                Delay = TimeSpan.FromSeconds(2),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true
            })
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions
            {
                // Status 0: no response. A 400 is about one email, not Azure.
                ShouldHandle = new PredicateBuilder()
                    .Handle<RequestFailedException>(e => e.Status is 0 or 429 or >= 500)
                    .Handle<TimeoutRejectedException>(),
                FailureRatio = 0.5,
                MinimumThroughput = 3,
                SamplingDuration = TimeSpan.FromMinutes(2),
                BreakDuration = TimeSpan.FromSeconds(30)
            })
            .AddTimeout(TimeSpan.FromSeconds(8)));

        services.AddSingleton(CreateSender);

        return services;
    }

    private static IEmailSender CreateSender(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<EmailOptions>>();

        return options.Value.Provider switch
        {
            EmailProvider.Acs => new AcsEmailSender(
                CreateAcsClient(options.Value), options,
                services.GetRequiredService<ResiliencePipelineProvider<string>>()
                    .GetPipeline(AcsPipeline)),
            EmailProvider.Smtp => new SmtpEmailSender(options),
            _ => ActivatorUtilities.CreateInstance<NullEmailSender>(services)
        };
    }

    private static EmailClient CreateAcsClient(EmailOptions options)
    {
        var clientOptions = new EmailClientOptions();
        // The pipeline and Service Bus do the retries. The SDK would also
        // repeat calls that may have sent the email.
        clientOptions.Retry.MaxRetries = 0;

        // The managed identity in Azure, or your "az login" locally.
        return new EmailClient(
            new Uri(options.AcsEndpoint),
            new DefaultAzureCredential(),
            clientOptions);
    }
}
