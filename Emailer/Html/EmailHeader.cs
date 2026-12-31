namespace QuotesApi.Emailer.Html;

/// <summary>Top of every email.</summary>
public static class EmailHeader
{
    public const string Html = """
        <tr>
          <td align="center" style="background-color:#1b1917;padding:28px 32px;">
            <p style="margin:0;font-family:Georgia,'Times New Roman',serif;font-size:28px;line-height:36px;font-weight:bold;color:#faf6ef;">&#8220;Quotes&#8221;</p>
            <p style="margin:4px 0 0;font-family:Arial,Helvetica,sans-serif;font-size:13px;line-height:20px;color:#d6cbb8;">Unimaginable experiences, put into words</p>
          </td>
        </tr>
        """;
}
