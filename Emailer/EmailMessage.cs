namespace QuotesApi.Emailer;

/// <summary>
/// One finished email, ready to send. Text is shown by email apps that do
/// not display HTML, and helps to keep the email out of spam folders.
/// </summary>
public sealed record EmailMessage(
    string To,
    string Subject,
    string Html,
    string Text);
