namespace QuotesApi.Emailer;

/// <summary>
/// Delivers a finished email. Knows nothing about templates, and throws if
/// the email could not be handed over: Service Bus then delivers the event again.
/// </summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}
