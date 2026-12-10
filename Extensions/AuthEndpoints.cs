using Microsoft.Extensions.Options;
using QuotesApi.Options;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Services;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Observability;
namespace QuotesApi.Extensions;

public static class AuthEndpointExtensions
{
    public static WebApplication MapAuthEndpoints(
        this WebApplication app)
    {
        var group = app.MapGroup("/api/auth");

        group.MapPost("/login", Login).AllowAnonymous();

        group.MapPost("/refresh", Refresh).AllowAnonymous();

        group.MapPost("/logout", Logout).AllowAnonymous();

        return app;
    }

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

        if (user == null)
        {
            return Results.Unauthorized();
        }

        bool isPasswordValid = BCrypt.Net.BCrypt.Verify(
            request.Password, user.PasswordHash);

        if (!isPasswordValid)
        {
            return Results.Unauthorized();
        }

        string accessToken =
            tokenService.GenerateAccessToken(user);

        string rawRefreshToken =
            tokenService.GenerateRefreshToken();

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
}

public record LoginRequest(string Email, string Password);

public record RefreshRequest(string RefreshToken);