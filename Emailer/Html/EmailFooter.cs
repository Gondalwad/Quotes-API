namespace QuotesApi.Emailer.Html;

/// <summary>Bottom of every email.</summary>
public static class EmailFooter
{
    public const string Html = """
        <tr>
          <td align="center" style="border-top:1px solid #e8dfd0;padding:20px 32px 24px;font-family:Arial,Helvetica,sans-serif;font-size:12px;line-height:18px;color:#6b6257;">
            This is an automatic message from Quotes. Replies are not read.
          </td>
        </tr>
        """;

    public const string Text =
        "--\nThis is an automatic message from Quotes. Replies are not read.";
}
