namespace QuotesApi.Emailer;

/// <summary>Used when Email:Provider is None: logs instead of sending.</summary>
public sealed class NullEmailSender(ILogger<NullEmailSender> logger) : IEmailSender
{
    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "Email is turned off, so '{Subject}' was not sent", message.Subject);

        return Task.CompletedTask;
    }
}
