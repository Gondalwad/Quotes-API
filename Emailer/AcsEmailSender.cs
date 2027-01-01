using Azure;
using Azure.Communication.Email;
using Microsoft.Extensions.Options;
using Polly;
using AcsMessage = Azure.Communication.Email.EmailMessage;

namespace QuotesApi.Emailer;

/// <summary>Sends through Azure Communication Services.</summary>
public sealed class AcsEmailSender(
    EmailClient client,
    IOptions<EmailOptions> options,
    ResiliencePipeline pipeline) : IEmailSender
{
    public async Task SendAsync(
        EmailMessage message, CancellationToken cancellationToken)
    {
        var content = new EmailContent(message.Subject)
        {
            Html = message.Html,
            PlainText = message.Text
        };
        var email = new AcsMessage(options.Value.SenderAddress, message.To, content);

        // Started: return once Azure has accepted the email. Waiting for
        // the delivery itself would hold up the rest of the queue.
        await pipeline.ExecuteAsync(
            async token => { await client.SendAsync(WaitUntil.Started, email, token); },
            cancellationToken);
    }
}
