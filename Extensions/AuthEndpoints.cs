using Microsoft.Extensions.Options;
using QuotesApi.Options;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Services;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Observability;
using System.Text;
using QuotesApi.Validators;
namespace QuotesApi.Extensions;

public static class AuthEndpointExtensions
{
    // Checked when the email is unknown, so that case takes as long as a
    // wrong password and response time doesn't reveal who has an account.
    private static readonly string UnknownUserHash =
        BCrypt.Net.BCrypt.HashPassword(Guid.NewGuid().ToString());

    public static WebApplication MapAuthEndpoints(
        this WebApplication app)
    {
        var group = app.MapGroup("/api/auth");

        group.MapPost("/login", Login).AllowAnonymous()
            .RequireRateLimiting(RateLimitingExtensions.LoginPolicy);

        group.MapPost("/refresh", Refresh).AllowAnonymous()
            .RequireRateLimiting(RateLimitingExtensions.RefreshPolicy);

        group.MapPost("/logout", Logout).AllowAnonymous();

        group.MapPost("/register", RegisterUser).AllowAnonymous()
            .RequireRateLimiting(RateLimitingExtensions.RegisterPolicy);

        return app;
    }

    // Endpoint for registering a new user
    // Validates the request body, checks for existing users, and creates a new user if valid.
    private static async Task<IResult> RegisterUser(
        RegisterUserRequest request,
        QuotesDbContext context,
        CancellationToken cancellationToken)
    {
        // check if request body is provided
        if (request == null)
        {
            return Results.BadRequest(
                "Request body is required.");
        }

        // validate request body
        if (string.IsNullOrWhiteSpace(request.Email) ||
            string.IsNullOrWhiteSpace(request.Password))
        {
            return Results.BadRequest(
                "Email and password are required.");
        }

        // validate email format and password strength
        if (!InputRules.IsValidEmail(request.Email))
        {
            return Results.BadRequest(
                "Invalid email format.");
        }

        if (request.Password.Length < InputRules.MinPasswordLength)
        {
            return Results.BadRequest(
                "Password must be at least 8 characters long.");
        }

        // BCrypt ignores everything after 72 bytes, so reject longer
        // passwords instead of silently using only part of them.
        if (Encoding.UTF8.GetByteCount(request.Password) > InputRules.MaxPasswordBytes)
        {
            return Results.BadRequest(
                "Password must be at most 72 bytes long.");
        }

        // check if a user with the same email already exists
        bool emailTaken = await context.Users.AnyAsync(
            u => u.Email == request.Email,
            cancellationToken);

        if (emailTaken)
        {
            return Results.Conflict(
                "A user with this email already exists.");
        }

        // create new user
        var user = new User
        {
            Email = request.Email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password)
        };

        // save the new user to the database
        context.Users.Add(user);
        // attempt to save the new user to the database
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsUniqueKeyViolation(ex))
        {
            return Results.Conflict(
                "A user with this email already exists.");
        }

        // return the new user's id and email .
        return Results.Created(
            (string?)null,
            new { id = user.Id, email = user.Email });
    }

    // Endpoint for user login
    // Validates the request body, checks user credentials, and returns access and refresh tokens if valid.
    private static async Task<IResult> Login(
        LoginRequest request,
        QuotesDbContext context,
        TokenService tokenService,
        IOptionsSnapshot<JwtOptions> jwtOptions,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Email) ||
            string.IsNullOrWhiteSpace(request.Password))
        {
            return Results.BadRequest(
                "Email and password are required.");
        }

        var user = await context.Users.FirstOrDefaultAsync(
            u => u.Email == request.Email,
            cancellationToken);

        // No 72-byte limit here: accounts created before the limit may have
        // longer passwords, and they must still be able to sign in.
        bool isPasswordValid = BCrypt.Net.BCrypt.Verify(
            request.Password, user?.PasswordHash ?? UnknownUserHash);

        // Same answer for both cases, so it does not reveal which was wrong.
        if (user == null || !isPasswordValid)
        {
            return Results.Unauthorized();
        }

        // generate access and refresh tokens for the user
        string accessToken =
            tokenService.GenerateAccessToken(user);
        // generate a raw refresh token
        string rawRefreshToken =
            tokenService.GenerateRefreshToken();
        // create a refresh token entity and save it to the database
        var refreshToken = tokenService.CreateRefreshToken(
            user.Id,
            rawRefreshToken,
            Guid.NewGuid());

        context.RefreshTokens.Add(refreshToken);

        await context.SaveChangesAsync(cancellationToken);

        return Results.Ok(new
        {
            access_token = accessToken,
            refresh_token = rawRefreshToken,
            expires_in = (int)jwtOptions.Value
                .AccessTokenLifetime.TotalSeconds
        });
    }

    private static async Task<IResult> Refresh(
        RefreshRequest request,
        QuotesDbContext context,
        TokenService tokenService,
        IOptionsSnapshot<JwtOptions> jwtOptions,
        IClock clock,
        ILogger<TokenService> logger,
        RefreshTokenValidator refreshTokenValidator,
        CancellationToken cancellationToken)
    {
        using var activity = Telemetry.Source.StartActivity("auth.refresh-token");
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            return Results.BadRequest(
                "Refresh token is required.");
        }

        string hashedToken =
            tokenService.HashToken(request.RefreshToken);

        DateTime now = clock.UtcNow.UtcDateTime;

        // Keep rotation and reuse detection atomic.
        await using var transaction =
            await context.Database.BeginTransactionAsync(
                cancellationToken);

        var oldToken =
            await context.RefreshTokens.FirstOrDefaultAsync(
                t => t.Token == hashedToken,
                cancellationToken);

        // Validate the refresh token using our new validator.
        var status = refreshTokenValidator.Validate(oldToken);

        // Detect reuse of an already replaced token.
        if (status == RefreshTokenStatus.Reused)
        {
            return await RevokeFamilyForReuse(
                context, transaction, logger, oldToken!, now,
                cancellationToken);
        }

        // Reject missing, revoked or expired tokens.
        if (status != RefreshTokenStatus.Valid || oldToken == null)
        {
            return Results.Unauthorized();
        }

        var user = await context.Users.FirstOrDefaultAsync(
            u => u.Id == oldToken.UserId,
            cancellationToken);

        if (user == null)
        {
            return Results.Unauthorized();
        }
        activity?.SetTag("user.id", user.Id);
        // Generate a new refresh token.
        string rawRefreshToken =
            tokenService.GenerateRefreshToken();

        var newToken = tokenService.CreateRefreshToken(
            user.Id,
            rawRefreshToken,
            oldToken.FamilyId);

        // Revoke the old token only if it is still active.
        int updated = await context.RefreshTokens
            .Where(t =>
                t.Id == oldToken.Id &&
                t.RevokedAt == null &&
                t.ReplacedByToken == null &&
                t.ExpiresAt > now)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(
                        t => t.RevokedAt, (DateTime?)now)
                    .SetProperty(
                        t => t.ReplacedByToken, newToken.Token),
                cancellationToken);

        // Handle concurrent refresh-token reuse.
        if (updated == 0)
        {
            return await RevokeFamilyForReuse(
                context, transaction, logger, oldToken, now,
                cancellationToken);
        }

        context.RefreshTokens.Add(newToken);

        await context.SaveChangesAsync(cancellationToken);

        string accessToken =
            tokenService.GenerateAccessToken(user);

        await transaction.CommitAsync(cancellationToken);
        activity?.SetTag("auth.result", "success");
        return Results.Ok(new
        {
            access_token = accessToken,
            refresh_token = rawRefreshToken,
            expires_in = (int)jwtOptions.Value
                .AccessTokenLifetime.TotalSeconds
        });
    }
    private static async Task<IResult> RevokeFamilyForReuse(
        QuotesDbContext context,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
        ILogger logger,
        RefreshToken reusedToken,
        DateTime now,
        CancellationToken cancellationToken)
    {
        int revoked = await context.RefreshTokens
            .Where(t =>
                t.FamilyId == reusedToken.FamilyId &&
                t.RevokedAt == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(
                    t => t.RevokedAt, (DateTime?)now),
                cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        logger.LogWarning(
            "SECURITY EVENT: Refresh token reuse detected " +
            "for UserId {UserId}, FamilyId {FamilyId}. " +
            "Revoked {RevokedCount} active token(s) in the family.",
            reusedToken.UserId,
            reusedToken.FamilyId,
            revoked);

        return Results.Unauthorized();
    }

    private static async Task<IResult> Logout(
        RefreshRequest request,
        QuotesDbContext context,
        TokenService tokenService,
        IClock clock,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            return Results.BadRequest(
                "Refresh token is required.");
        }

        string hashedToken =
            tokenService.HashToken(request.RefreshToken);

        DateTime now = clock.UtcNow.UtcDateTime;

        await context.RefreshTokens
            .Where(t =>
                t.Token == hashedToken &&
                t.RevokedAt == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(
                    t => t.RevokedAt, (DateTime?)now),
                cancellationToken);

        return Results.NoContent();
    }

    // 2601: duplicate key in a unique index; 2627: unique constraint.
    private static bool IsUniqueKeyViolation(DbUpdateException ex) =>
        ex.InnerException is Microsoft.Data.SqlClient.SqlException
        {
            Number: 2601 or 2627
        };
}

public record LoginRequest(string Email, string Password);

// Validated by RegisterUser: email format and length, password length.
public record RegisterUserRequest(string Email, string Password);

public record RefreshRequest(string RefreshToken);
