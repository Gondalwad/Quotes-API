using QuotesApi.Models;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using QuotesApi.Options;

namespace QuotesApi.Services;

public class TokenService
{
    // Reused by every request and rebuilt only if the configured key
    // changes. Both objects are safe to share between threads.
    private static readonly JwtSecurityTokenHandler TokenHandler = new();
    private static CachedCredentials? _cachedCredentials;

    private readonly JwtOptions _jwt;
    private readonly IClock _clock;

    // TokenService is scoped, so IOptionsSnapshot gives it the "Jwt"
    // section as it is at the start of each request (picks up changes).
    public TokenService(
        IOptionsSnapshot<JwtOptions> jwtOptions,
        IClock clock)
    {
        _jwt = jwtOptions.Value;
        _clock = clock;
    }

    public string GenerateAccessToken(User user)
    {
        Claim[] claims = new Claim[]
        {
            new Claim(JwtRegisteredClaimNames.Sub,
                user.Id.ToString()),

            new Claim(JwtRegisteredClaimNames.Email,
                user.Email),

            new Claim(JwtRegisteredClaimNames.Jti,
                Guid.NewGuid().ToString()),
            
            new Claim("scope", "quotes.write collections.write"),
            
        };

        var token = new JwtSecurityToken(
            issuer: _jwt.Issuer,
            audience: _jwt.Audience,
            claims: claims,
            expires: _clock.UtcNow.UtcDateTime
                .Add(_jwt.AccessTokenLifetime),
            signingCredentials: GetSigningCredentials(_jwt.SigningKey));

        return TokenHandler.WriteToken(token);
    }

    // Returns the shared credentials, creating them on first use or when
    // the configured key has changed.
    private static SigningCredentials GetSigningCredentials(string signingKey)
    {
        // Two requests may both rebuild it after a key change; that is
        // harmless, since each one uses the credentials for its own key.
        var cached = Volatile.Read(ref _cachedCredentials);

        if (cached is null || cached.SigningKey != signingKey)
        {
            cached = new CachedCredentials(signingKey, new SigningCredentials(
                new SymmetricSecurityKey(Convert.FromBase64String(signingKey)),
                SecurityAlgorithms.HmacSha256));

            Volatile.Write(ref _cachedCredentials, cached);
        }

        return cached.Credentials;
    }

    // Keeps the key with the credentials, so a key change can be detected.
    private sealed record CachedCredentials(
        string SigningKey, SigningCredentials Credentials);

    public string GenerateRefreshToken()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(32);

        return Convert.ToBase64String(bytes);
    }

    public string HashToken(string token)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(token);

        byte[] hash = SHA256.HashData(bytes);

        return Convert.ToHexString(hash);
    }

    public RefreshToken CreateRefreshToken(
        int userId,
        string rawToken,
        Guid familyId)
    {
        if (_jwt.RefreshTokenLifetime <= TimeSpan.Zero)
        {
            throw new InvalidOperationException(
                "Jwt:RefreshTokenLifetime must be configured to a positive value.");
        }

        var refreshToken = new RefreshToken
        {
            Token = HashToken(rawToken),
            UserId = userId,
            FamilyId = familyId,
            ExpiresAt = _clock.UtcNow.UtcDateTime
                .Add(_jwt.RefreshTokenLifetime)
        };

        return refreshToken;
    }
}