using Azure;
using Azure.Communication.Email;
using Microsoft.Extensions.Options;
using AcsMessage = Azure.Communication.Email.EmailMessage;

namespace QuotesApi.Emailer;

/// <summary>Sends through Azure Communication Services.</summary>
public sealed class AcsEmailSender(
    EmailClient client, IOptions<EmailOptions> options) : IEmailSender
{
    public Task SendAsync(
        EmailMessage message, CancellationToken cancellationToken)
    {
        var content = new EmailContent(message.Subject)
        {
            Html = message.Html,
            PlainText = message.Text
        };

        // Started: return once Azure has accepted the email. Waiting for
        // the delivery itself would hold up the rest of the queue.
        return client.SendAsync(
            WaitUntil.Started,
            new AcsMessage(options.Value.SenderAddress, message.To, content),
            cancellationToken);
    }
}
