namespace QuotesApi.Options;

/// <summary>
/// Typed view of the "Jwt" configuration section.
/// Non-secret values live in appsettings.json. SigningKey is a secret:
/// user-secrets locally, a Key Vault reference in production.
/// </summary>
public record JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; init; } = string.Empty;

    public string Audience { get; init; } = string.Empty;

    /// <summary>Base64-encoded HMAC-SHA256 key (at least 32 bytes).</summary>
    public string SigningKey { get; init; } = string.Empty;

    public TimeSpan AccessTokenLifetime { get; init; }

    public TimeSpan RefreshTokenLifetime { get; init; }

    /// <summary>
    /// How long a refresh token still works after it was replaced. Covers
    /// tabs that refresh together; keep it short, and use zero to turn it off.
    /// </summary>
    public TimeSpan RefreshTokenReuseGrace { get; init; } = TimeSpan.FromSeconds(30);
}
