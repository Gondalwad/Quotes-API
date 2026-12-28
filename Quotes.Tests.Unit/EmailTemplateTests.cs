using QuotesApi.Emailer;
using QuotesApi.Emailer.Html;
using QuotesApi.Emailer.Html.Bodies;

namespace Quotes.Tests.Unit;

public class EmailTemplateTests
{
    private const string AppUrl = "https://quotes.example.com";

    [Fact]
    public void Build_PutsTheBodyBetweenHeaderAndFooter()
    {
        var body = new AccountCreatedBody("user@example.com", AppUrl);

        var email = EmailTemplate.Build("user@example.com", body);

        Assert.Equal("user@example.com", email.To);
        Assert.Equal(body.Subject, email.Subject);
        Assert.StartsWith("<!DOCTYPE html>", email.Html);
        Assert.EndsWith("</html>", email.Html);

        var header = email.Html.IndexOf(EmailHeader.Html, StringComparison.Ordinal);
        var content = email.Html.IndexOf(body.Html, StringComparison.Ordinal);
        var footer = email.Html.IndexOf(EmailFooter.Html, StringComparison.Ordinal);
        Assert.True(0 < header && header < content && content < footer);
    }

    [Fact]
    public void AccountCreated_HasTheAddressAndLink_InBothVersions()
    {
        var body = new AccountCreatedBody("user@example.com", AppUrl);

        Assert.Contains("user@example.com", body.Html);
        Assert.Contains($"href=\"{AppUrl}\"", body.Html);
        Assert.Contains("user@example.com", body.Text);
        Assert.Contains(AppUrl, body.Text);
        Assert.DoesNotContain("<", body.Text);
    }

    [Fact]
    public void AccountCreated_WithoutAnAppUrl_HasNoButton()
    {
        var body = new AccountCreatedBody("user@example.com", "");

        Assert.DoesNotContain("href", body.Html);
        Assert.DoesNotContain("Start reading", body.Text);
    }

    [Fact]
    public void AccountCreated_EncodesTheAddress()
    {
        var body = new AccountCreatedBody("<script>alert(1)</script>@example.com", AppUrl);

        Assert.DoesNotContain("<script>", body.Html);
        Assert.Contains("&lt;script&gt;", body.Html);
    }
}
