namespace QuotesApi.Emailer;

public enum EmailProvider
{
    /// <summary>Nothing is sent. The API works normally without email.</summary>
    None,

    /// <summary>A local test inbox such as Mailpit: no login, no TLS.</summary>
    Smtp,

    /// <summary>Azure Communication Services.</summary>
    Acs
}

/// <summary>
/// Typed view of the "Email" configuration section. It holds no secrets:
/// Azure is called with the app's managed identity.
/// </summary>
public record EmailOptions
{
    public const string SectionName = "Email";

    public EmailProvider Provider { get; init; } = EmailProvider.None;

    /// <summary>The From address. With Acs it must belong to a linked domain.</summary>
    public string SenderAddress { get; init; } = string.Empty;

    /// <summary>Acs only, e.g. https://my-resource.communication.azure.com.</summary>
    public string AcsEndpoint { get; init; } = string.Empty;

    /// <summary>Smtp only.</summary>
    public string SmtpHost { get; init; } = "localhost";

    /// <summary>Smtp only. 1025 is Mailpit's port.</summary>
    public int SmtpPort { get; init; } = 1025;

    /// <summary>The UI's address, for the button. No button when empty.</summary>
    public string AppUrl { get; init; } = string.Empty;

    /// <summary>Wait before the 2nd attempt; the 3rd waits twice as long.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long a shutdown waits for queued emails. Must stay below the
    /// 30 seconds that the host allows for the whole shutdown.
    /// </summary>
    public TimeSpan ShutdownDrainTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public bool HasValidSender =>
        Provider == EmailProvider.None ||
        System.Net.Mail.MailAddress.TryCreate(SenderAddress, out _);

    public bool HasValidServer => Provider switch
    {
        EmailProvider.Acs => IsUrl(AcsEndpoint, Uri.UriSchemeHttps),
        EmailProvider.Smtp => !string.IsNullOrWhiteSpace(SmtpHost) &&
                              SmtpPort is > 0 and <= 65535,
        _ => true
    };

    public bool HasValidAppUrl =>
        AppUrl.Length == 0 ||
        IsUrl(AppUrl, Uri.UriSchemeHttps) || IsUrl(AppUrl, Uri.UriSchemeHttp);

    public bool HasValidTimes =>
        RetryDelay >= TimeSpan.Zero &&
        RetryDelay <= TimeSpan.FromMinutes(5) &&
        ShutdownDrainTimeout >= TimeSpan.Zero &&
        ShutdownDrainTimeout <= TimeSpan.FromSeconds(25);

    private static bool IsUrl(string value, string scheme) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == scheme;
}
