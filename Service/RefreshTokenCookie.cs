using Microsoft.Extensions.Options;
using QuotesApi.Options;

namespace QuotesApi.Services;

/// <summary>
/// Reads and writes the refresh token cookie. The token is never in a
/// response body, so scripts on the page cannot read it.
/// </summary>
public class RefreshTokenCookie
{
    // The gateway forwards only this cookie: keep the name in step with
    // gateway/src/gateway.js in QuoteUI.
    public const string Name = "quotes_refresh";

    // Browsers send the cookie to the auth endpoints only.
    private const string Path = "/api/auth";

    private readonly RefreshCookieOptions _cookie;
    private readonly JwtOptions _jwt;

    public RefreshTokenCookie(
        IOptionsSnapshot<RefreshCookieOptions> cookieOptions,
        IOptionsSnapshot<JwtOptions> jwtOptions)
    {
        _cookie = cookieOptions.Value;
        _jwt = jwtOptions.Value;
    }

    /// <summary>The token sent by the browser, or null.</summary>
    public static string? Read(HttpRequest request) =>
        request.Cookies.TryGetValue(Name, out var token) &&
        !string.IsNullOrWhiteSpace(token)
            ? token
            : null;

    /// <summary>Stores the token for as long as it is valid.</summary>
    public void Write(HttpResponse response, string token) =>
        response.Cookies.Append(Name, token, CreateOptions(_jwt.RefreshTokenLifetime));

    /// <summary>
    /// Removes the cookie. Browsers only replace a cookie whose attributes
    /// match, so this uses the same ones as Write.
    /// </summary>
    public void Clear(HttpResponse response) =>
        response.Cookies.Append(Name, "", CreateOptions(TimeSpan.Zero));

    private CookieOptions CreateOptions(TimeSpan maxAge)
    {
        var options = new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = _cookie.SameSite,
            Path = Path,
            MaxAge = maxAge
        };

        if (_cookie.Partitioned)
            options.Extensions.Add("Partitioned");

        return options;
    }
}
