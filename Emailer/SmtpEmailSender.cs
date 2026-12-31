using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using Microsoft.Extensions.Options;

namespace QuotesApi.Emailer;

/// <summary>
/// Sends to a local test inbox such as Mailpit. It has no login or TLS, so
/// it is not meant for a real mail server.
/// </summary>
public sealed class SmtpEmailSender(IOptions<EmailOptions> options) : IEmailSender
{
    private readonly EmailOptions _options = options.Value;

    public async Task SendAsync(
        EmailMessage message, CancellationToken cancellationToken)
    {
        using var mail = new MailMessage(_options.SenderAddress, message.To)
        {
            Subject = message.Subject,
            SubjectEncoding = Encoding.UTF8,
            Body = message.Text,
            BodyEncoding = Encoding.UTF8
        };

        // Added after the text: email apps show the last version they support.
        mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(
            message.Html, Encoding.UTF8, MediaTypeNames.Text.Html));

        // SmtpClient handles one email at a time, so each send gets its own.
        using var client = new SmtpClient(_options.SmtpHost, _options.SmtpPort);
        await client.SendMailAsync(mail, cancellationToken);
    }
}
