namespace QuotesApi.Options;

/// <summary>
/// Typed view of the "RefreshCookie" configuration section. The cookie is
/// always HttpOnly and Secure; only what depends on the domains is
/// configurable.
/// </summary>
public record RefreshCookieOptions
{
    public const string SectionName = "RefreshCookie";

    /// <summary>
    /// None while the UI and the gateway are on different sites
    /// (azurestaticapps.net and azurewebsites.net). Use Strict once both are
    /// under one custom domain.
    /// </summary>
    public SameSiteMode SameSite { get; init; } = SameSiteMode.None;

    /// <summary>
    /// Ties the cookie to the UI's site, so browsers that block ordinary
    /// third-party cookies can still accept it. Not needed with Strict.
    /// </summary>
    public bool Partitioned { get; init; } = true;
}
