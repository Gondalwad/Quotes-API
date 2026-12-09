using QuotesApi.Models;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace QuotesApi.Services;

public class TokenService
{
    private readonly IConfiguration _configuration;
    private readonly IClock _clock;

    public TokenService(
        IConfiguration configuration,
        IClock clock)
    {
        _configuration = configuration;
        _clock = clock;
    }

    public string GenerateAccessToken(User user)
    {
        string secretKey = _configuration["Jwt:Key"]!;

        byte[] keyBytes = Convert.FromBase64String(secretKey);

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

        int expiryMinutes =
            _configuration.GetValue<int>("Jwt:ExpiryMinutes");

        var token = new JwtSecurityToken(
            issuer: _configuration["Jwt:Issuer"],
            audience: _configuration["Jwt:Audience"],
            claims: claims,
            expires: _clock.UtcNow.UtcDateTime
                .AddMinutes(expiryMinutes),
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
        int expiryDays = _configuration
            .GetValue<int>("Jwt:RefreshTokenExpiryDays");

        if (expiryDays <= 0)
        {
            throw new InvalidOperationException(
                "Jwt:RefreshTokenExpiryDays must be configured to a positive value.");
        }

        var refreshToken = new RefreshToken
        {
            Token = HashToken(rawToken),
            UserId = userId,
            FamilyId = familyId,
            ExpiresAt = _clock.UtcNow.UtcDateTime
                .AddDays(expiryDays)
        };

        return refreshToken;
    }
}