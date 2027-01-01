using Microsoft.Extensions.Options;
using QuotesApi.Options;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Services;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Observability;
using System.Text;
using System.Text.Json;
using QuotesApi.Validators;
using QuotesApi.Messaging;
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
            .RequireRateLimiting(RateLimitingExtensions.RefreshPolicy)
            .AddEndpointFilter<ClientHeaderFilter>();

        group.MapPost("/logout", Logout).AllowAnonymous()
            .AddEndpointFilter<ClientHeaderFilter>();

        group.MapPost("/register", RegisterUser).AllowAnonymous()
            .RequireRateLimiting(RateLimitingExtensions.RegisterPolicy);

        return app;
    }

    // Endpoint for registering a new user
    // Validates the request body, checks for existing users, and creates a new user if valid.
    private static async Task<IResult> RegisterUser(
        RegisterUserRequest request,
        QuotesDbContext context,
        OutboxRelay outbox,
        IClock clock,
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

        var passwordHash = BCrypt.Net.BCrypt.HashPassword(request.Password);

        // A retry runs the whole transaction again, so each attempt starts
        // with an empty context.
        return await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            context.ChangeTracker.Clear();

            // create new user
            var user = new User
            {
                Email = request.Email,
                PasswordHash = passwordHash
            };

            // The user and the event are committed together or not at all.
            await using var transaction =
                await context.Database.BeginTransactionAsync(cancellationToken);

            // save the new user to the database
            context.Users.Add(user);
            // attempt to save the new user to the database
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.IsUniqueKeyViolation())
            {
                return Results.Conflict(
                    "A user with this email already exists.");
            }

            // OutboxRelay publishes this event to Service Bus. It needs the user's
            // ID, which the database created in the save above.
            context.OutboxMessages.Add(new OutboxMessage
            {
                Payload = JsonSerializer.Serialize(
                    new UserRegistered(user.Id, user.Email, clock.UtcNow)),
                CreatedAt = clock.UtcNow
            });
        
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            outbox.Wake();

            // return the new user's id and email .
            return Results.Created(
                (string?)null,
                new { id = user.Id, email = user.Email });
        });
    }

    // Endpoint for user login
    // Validates the request body and checks the credentials. Returns the access
    // token in the body and the refresh token in an HttpOnly cookie.
    private static async Task<IResult> Login(
        LoginRequest request,
        QuotesDbContext context,
        HttpContext httpContext,
        TokenService tokenService,
        RefreshTokenCookie refreshCookie,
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

        refreshCookie.Write(httpContext.Response, rawRefreshToken);

        return SignedIn(user, accessToken, jwtOptions.Value);
    }

    // Body shared by login and refresh. The UI needs the email after a page
    // reload, when it no longer has the login form's value.
    private static IResult SignedIn(
        User user, string accessToken, JwtOptions jwt) =>
        Results.Ok(new
        {
            access_token = accessToken,
            expires_in = (int)jwt.AccessTokenLifetime.TotalSeconds,
            email = user.Email
        });

    // Exchanges the refresh token cookie for a new access token and a new
    // cookie. Each refresh token is meant to be used once: see WasJustReplaced
    // for the exception.
    private static async Task<IResult> Refresh(
        QuotesDbContext context,
        HttpContext httpContext,
        TokenService tokenService,
        RefreshTokenCookie refreshCookie,
        IOptionsSnapshot<JwtOptions> jwtOptions,
        IClock clock,
        ILogger<TokenService> logger,
        RefreshTokenValidator refreshTokenValidator,
        CancellationToken cancellationToken)
    {
        using var activity = Telemetry.Source.StartActivity("auth.refresh-token");

        if (RefreshTokenCookie.Read(httpContext.Request) is not { } currentToken)
        {
            return Results.Unauthorized();
        }

        string hashedToken = tokenService.HashToken(currentToken);

        DateTime now = clock.UtcNow.UtcDateTime;

        // A retry runs the whole transaction again, so each attempt starts
        // with an empty context.
        return await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            context.ChangeTracker.Clear();

            // Keep rotation and reuse detection atomic.
            await using var transaction =
                await context.Database.BeginTransactionAsync(
                    cancellationToken);

            var oldToken = await FindTokenAsync(context, hashedToken, cancellationToken);
            var status = refreshTokenValidator.Validate(oldToken);

            string rawRefreshToken = tokenService.GenerateRefreshToken();

            // Replace the old token only if it is still active.
            if (status == RefreshTokenStatus.Valid &&
                !await TryReplaceAsync(
                    context, oldToken!.Id, tokenService.HashToken(rawRefreshToken),
                    now, cancellationToken))
            {
                // Another request replaced or revoked it a moment ago: look again.
                oldToken = await FindTokenAsync(context, hashedToken, cancellationToken);
                status = refreshTokenValidator.Validate(oldToken);
            }

            // An already replaced token normally means it was stolen.
            if (status == RefreshTokenStatus.Reused)
            {
                if (!await WasJustReplaced(
                        context, oldToken!, now,
                        jwtOptions.Value.RefreshTokenReuseGrace, cancellationToken))
                {
                    refreshCookie.Clear(httpContext.Response);

                    return await RevokeFamilyForReuse(
                        context, transaction, logger, oldToken!, now,
                        cancellationToken);
                }
            }
            // Missing, revoked or expired token.
            else if (status != RefreshTokenStatus.Valid)
            {
                refreshCookie.Clear(httpContext.Response);
                return Results.Unauthorized();
            }

            // The foreign key guarantees that the user exists.
            var user = await context.Users.SingleAsync(
                u => u.Id == oldToken!.UserId,
                cancellationToken);

            activity?.SetTag("user.id", user.Id);

            context.RefreshTokens.Add(tokenService.CreateRefreshToken(
                user.Id, rawRefreshToken, oldToken!.FamilyId));

            await context.SaveChangesAsync(cancellationToken);

            string accessToken =
                tokenService.GenerateAccessToken(user);

            await transaction.CommitAsync(cancellationToken);
            activity?.SetTag("auth.result", "success");

            refreshCookie.Write(httpContext.Response, rawRefreshToken);

            return SignedIn(user, accessToken, jwtOptions.Value);
        });
    }

    // Not tracked: Refresh may read the same row twice and must see changes.
    private static Task<RefreshToken?> FindTokenAsync(
        QuotesDbContext context,
        string hashedToken,
        CancellationToken cancellationToken) =>
        context.RefreshTokens
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Token == hashedToken, cancellationToken);

    // One UPDATE that also checks the token is still active, so only one of
    // several simultaneous requests can succeed. Returns whether it did.
    private static async Task<bool> TryReplaceAsync(
        QuotesDbContext context,
        int tokenId,
        string newTokenHash,
        DateTime now,
        CancellationToken cancellationToken)
    {
        int updated = await context.RefreshTokens
            .Where(t =>
                t.Id == tokenId &&
                t.RevokedAt == null &&
                t.ReplacedByToken == null &&
                t.ExpiresAt > now)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(
                        t => t.RevokedAt, (DateTime?)now)
                    .SetProperty(
                        t => t.ReplacedByToken, newTokenHash),
                cancellationToken);

        return updated == 1;
    }

    // Two tabs that reload together send the same cookie, and a reload can
    // interrupt a refresh before the new cookie arrives. Neither is theft, so
    // a token may be used again for a few seconds after it was replaced.
    // Requiring another active token in the family means this never works
    // after signing out or after theft was detected.
    private static async Task<bool> WasJustReplaced(
        QuotesDbContext context,
        RefreshToken token,
        DateTime now,
        TimeSpan grace,
        CancellationToken cancellationToken) =>
        token.RevokedAt is { } replacedAt &&
        now - replacedAt < grace &&
        await context.RefreshTokens.AnyAsync(
            t => t.FamilyId == token.FamilyId &&
                 t.RevokedAt == null &&
                 t.ExpiresAt > now,
            cancellationToken);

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

    // Ends this login by revoking its whole token family, because one login
    // can have more than one active token (see WasJustReplaced). Always
    // succeeds, so signing out twice is harmless.
    private static async Task<IResult> Logout(
        QuotesDbContext context,
        HttpContext httpContext,
        TokenService tokenService,
        RefreshTokenCookie refreshCookie,
        IClock clock,
        CancellationToken cancellationToken)
    {
        if (RefreshTokenCookie.Read(httpContext.Request) is { } currentToken)
        {
            string hashedToken = tokenService.HashToken(currentToken);

            DateTime now = clock.UtcNow.UtcDateTime;

            await context.RefreshTokens
                .Where(t =>
                    t.RevokedAt == null &&
                    context.RefreshTokens.Any(current =>
                        current.Token == hashedToken &&
                        current.FamilyId == t.FamilyId))
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(
                        t => t.RevokedAt, (DateTime?)now),
                    cancellationToken);
        }

        refreshCookie.Clear(httpContext.Response);

        return Results.NoContent();
    }

    // 2601: duplicate key in a unique index; 2627: unique constraint.
}

public record LoginRequest(string Email, string Password);

// Validated by RegisterUser: email format and length, password length.
public record RegisterUserRequest(string Email, string Password);
