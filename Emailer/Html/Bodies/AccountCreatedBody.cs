using System.Text.Encodings.Web;

namespace QuotesApi.Emailer.Html.Bodies;

/// <summary>Greets a user who has just registered.</summary>
/// <param name="Email">The address they registered with.</param>
/// <param name="AppUrl">Where the button leads. No button when empty.</param>
public sealed record AccountCreatedBody(string Email, string AppUrl) : IEmailBody
{
    public string Subject => "Welcome to Quotes";

    public string Html => $"""
        <tr>
          <td style="padding:36px 32px 8px;font-family:Arial,Helvetica,sans-serif;font-size:16px;line-height:26px;color:#3d3832;">
            <h1 style="margin:0 0 16px;font-family:Georgia,'Times New Roman',serif;font-size:26px;line-height:34px;color:#1b1917;">Welcome! Your account is ready.</h1>
            <p style="margin:0 0 16px;">Thank you for joining Quotes. You can now sign in as <strong>{HtmlEncoder.Default.Encode(Email)}</strong>.</p>
            <p style="margin:0 0 8px;">Here is what you can do:</p>
            <table role="presentation" cellpadding="0" cellspacing="0" border="0" style="font-size:16px;line-height:26px;color:#3d3832;">
              <tr><td valign="top" style="padding:4px 12px 4px 0;color:#8a4b1f;">&#10077;</td><td style="padding:4px 0;"><strong>Read and search</strong> quotes by text or author</td></tr>
              <tr><td valign="top" style="padding:4px 12px 4px 0;color:#8a4b1f;">&#10077;</td><td style="padding:4px 0;"><strong>Share</strong> the quotes that stay with you</td></tr>
              <tr><td valign="top" style="padding:4px 12px 4px 0;color:#8a4b1f;">&#10077;</td><td style="padding:4px 0;"><strong>Collect</strong> your favourites in one place</td></tr>
            </table>
          </td>
        </tr>
        {ButtonHtml}
        <tr>
          <td style="padding:16px 32px 32px;font-family:Arial,Helvetica,sans-serif;font-size:14px;line-height:22px;color:#6b6257;">
            Did you not create this account? Someone may have typed your address by mistake. You can ignore this email.
          </td>
        </tr>
        """;

    public string Text => $"""
        Welcome! Your account is ready.

        Thank you for joining Quotes. You can now sign in as {Email}.

        Here is what you can do:
        - Read and search quotes by text or author
        - Share the quotes that stay with you
        - Collect your favourites in one place
        {(AppUrl.Length == 0 ? "" : $"\nStart reading: {AppUrl}\n")}
        Did you not create this account? Someone may have typed your address by mistake. You can ignore this email.
        """;

    private string ButtonHtml => AppUrl.Length == 0 ? "" : $"""
        <tr>
          <td align="center" style="padding:20px 32px;">
            <table role="presentation" cellpadding="0" cellspacing="0" border="0">
              <tr>
                <td align="center" style="background-color:#8a4b1f;border-radius:6px;">
                  <a href="{HtmlEncoder.Default.Encode(AppUrl)}" style="display:inline-block;padding:14px 32px;font-family:Arial,Helvetica,sans-serif;font-size:16px;font-weight:bold;color:#ffffff;text-decoration:none;">Start reading</a>
                </td>
              </tr>
            </table>
          </td>
        </tr>
        """;
}
