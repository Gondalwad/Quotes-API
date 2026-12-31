namespace QuotesApi.Emailer.Html;

/// <summary>
/// The part that differs between emails. To add an email, add a class in
/// Bodies/; EmailTemplate puts the shared header and footer around it.
/// </summary>
public interface IEmailBody
{
    string Subject { get; }

    /// <summary>
    /// Table rows. Anything a user typed must go through HtmlEncoder, or
    /// they could put their own HTML into our emails.
    /// </summary>
    string Html { get; }

    /// <summary>The same content without HTML.</summary>
    string Text { get; }
}
