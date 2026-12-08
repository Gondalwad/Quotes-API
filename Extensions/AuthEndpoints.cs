using QuotesApi.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;

namespace QuotesApi.Extensions;

public static class AuthEndpointExtensions
{
    public static WebApplication MapAuthEndpoints(
        this WebApplication app)
    {
        var group = app.MapGroup("/api/auth");

        group.MapPost("/login", Login);

        return app;
    }

    private static async Task<IResult> Login(
        LoginRequest request,
        QuotesDbContext context,
        IConfiguration configuration,
        IClock clock,
        CancellationToken cancellationToken)
    {
        // Validate the login request
        if (string.IsNullOrWhiteSpace(request.Email))
        {
            return Results.BadRequest("Email is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Password))
        {
            return Results.BadRequest("Password is required.");
        }

        // Find the user in the database
        var user = await context.Users.FirstOrDefaultAsync(
            u => u.Email == request.Email,
            cancellationToken);

        if (user == null)
        {
            return Results.Unauthorized();
        }

        // Compare the entered password with the stored hash
        bool isPasswordValid = BCrypt.Net.BCrypt.Verify(
            request.Password, user.PasswordHash);

        if (!isPasswordValid)
        {
            return Results.Unauthorized();
        }

        // Get the secret key from configuration
        string secretKey = configuration["Jwt:Key"]!;

        byte[] keyBytes = Convert.FromBase64String(secretKey);

        var securityKey = new SymmetricSecurityKey(keyBytes);

        // Specify the algorithm used to sign the JWT
        var credentials = new SigningCredentials(
            securityKey, SecurityAlgorithms.HmacSha256);

        // Store user information inside the JWT
        Claim[] claims = new Claim[]
        {
            new Claim(JwtRegisteredClaimNames.Sub,
                user.Id.ToString()),

            new Claim(JwtRegisteredClaimNames.Email,
                user.Email)
        };

        // Get JWT configuration
        string issuer = configuration["Jwt:Issuer"]!;
        string audience = configuration["Jwt:Audience"]!;

        int expiryMinutes =
            configuration.GetValue<int>("Jwt:ExpiryMinutes");

        DateTime expiryTime =
            clock.UtcNow.UtcDateTime.AddMinutes(expiryMinutes);

        // Create the JWT
        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            expires: expiryTime,
            signingCredentials: credentials);

        // Convert the JWT object into a token string
        var tokenHandler = new JwtSecurityTokenHandler();

        string accessToken = tokenHandler.WriteToken(token);

        // Generate a random refresh token
        byte[] refreshTokenBytes =
            RandomNumberGenerator.GetBytes(32);

        string refreshToken =
            Convert.ToBase64String(refreshTokenBytes);

        // Return the authentication response
        return Results.Ok(new
        {
            access_token = accessToken,
            refresh_token = refreshToken,
            expires_in = expiryMinutes * 60
        });
    }
}

public record LoginRequest(string Email, string Password);