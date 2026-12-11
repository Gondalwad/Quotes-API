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
        byte[] keyBytes = Convert.FromBase64String(_jwt.SigningKey);

        var securityKey = new SymmetricSecurityKey(keyBytes);

        var credentials = new SigningCredentials(
            securityKey, SecurityAlgorithms.HmacSha256);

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
            signingCredentials: credentials);

        var tokenHandler = new JwtSecurityTokenHandler();

        return tokenHandler.WriteToken(token);
    }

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