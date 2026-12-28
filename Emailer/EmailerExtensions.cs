using Azure.Communication.Email;
using Azure.Identity;
using Microsoft.Extensions.Options;

namespace QuotesApi.Emailer;

public static class EmailerExtensions
{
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
            .Validate(o => o.HasValidTimes,
                "Email:RetryDelay must be 0 to 5 minutes and " +
                "Email:ShutdownDrainTimeout 0 to 25 seconds.")
            .ValidateOnStart();

        services.AddSingleton<EmailQueue>();
        services.AddSingleton(CreateSender);
        services.AddHostedService<EmailWorker>();

        return services;
    }

    private static IEmailSender CreateSender(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<EmailOptions>>();

        return options.Value.Provider switch
        {
            EmailProvider.Acs => new AcsEmailSender(
                CreateAcsClient(options.Value), options),
            EmailProvider.Smtp => new SmtpEmailSender(options),
            _ => ActivatorUtilities.CreateInstance<NullEmailSender>(services)
        };
    }

    private static EmailClient CreateAcsClient(EmailOptions options)
    {
        var clientOptions = new EmailClientOptions();
        // EmailWorker does the retries, so they are all in one place.
        clientOptions.Retry.MaxRetries = 0;

        // The managed identity in Azure, or your "az login" locally.
        return new EmailClient(
            new Uri(options.AcsEndpoint),
            new DefaultAzureCredential(),
            clientOptions);
    }
}
