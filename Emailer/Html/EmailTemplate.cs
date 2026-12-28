using System.Text.Encodings.Web;

namespace QuotesApi.Emailer.Html;

/// <summary>
/// Header + body + footer = one complete email. Email apps such as Outlook
/// ignore much of modern CSS, hence the tables and inline styles.
/// </summary>
public static class EmailTemplate
{
    public static EmailMessage Build(string to, IEmailBody body) =>
        new(to, body.Subject, BuildHtml(body), $"{body.Text}\n\n{EmailFooter.Text}\n");

    private static string BuildHtml(IEmailBody body) => $"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{HtmlEncoder.Default.Encode(body.Subject)}</title>
        </head>
        <body style="margin:0;padding:0;background-color:#faf6ef;">
        <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#faf6ef;">
        <tr>
        <td align="center" style="padding:32px 12px;">
        <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="max-width:560px;background-color:#ffffff;border:1px solid #e8dfd0;">
        {EmailHeader.Html}
        {body.Html}
        {EmailFooter.Html}
        </table>
        </td>
        </tr>
        </table>
        </body>
        </html>
        """;
}
