
using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Repositories;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using QuotesApi.Services;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using QuotesApi.Authorization;
namespace QuotesApi.Extensions;

public static class InfrastructureExtensions
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddDbContext<QuotesDbContext>(options =>
            options.UseSqlite(
                configuration.GetConnectionString("DefaultConnection")));

        services.AddScoped<IQuoteRepository, QuoteRepository>();
        services.AddScoped<ICollectionRepository, CollectionRepository>();
        services.AddSingleton<IClock, SystemClock>(); // added singledton for IClock and SystemClock
        services.AddScoped<TokenService>();
        services.AddScoped<RefreshTokenValidator>();
        var key = Convert.FromBase64String(
    configuration["Jwt:Key"]!);

    var tenantId = configuration["Entra:TenantId"];
    var clientId = configuration["Entra:ClientId"];

    var entraIssuer = $"https://login.microsoftonline.com/{tenantId}/v2.0";

    // Both schemes are registered and every policy lists both of them.
    // Each scheme fully validates the token (signature, issuer, audience,
    // lifetime) on its own, so nothing is read from the token before it
    // is validated.
    services.AddAuthentication(AuthSchemes.Internal)
        .AddJwtBearer(AuthSchemes.Internal, options =>
        {
            options.MapInboundClaims = false; 
            options.TokenValidationParameters =
                new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,

                    ValidIssuer = configuration["Jwt:Issuer"],
                    ValidAudience = configuration["Jwt:Audience"],

                    IssuerSigningKey = new SymmetricSecurityKey(key),

                    ValidAlgorithms = new[]
                    {
                        SecurityAlgorithms.HmacSha256
                    },

                    ClockSkew = TimeSpan.Zero,

                    // Identifies which scheme validated the principal.
                    AuthenticationType = AuthSchemes.Internal
                };
        }).AddJwtBearer(AuthSchemes.Entra, options =>
        {
            options.Authority = entraIssuer;
            options.Audience = clientId;
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ValidIssuer = entraIssuer,
                ValidAudience = clientId,
                ClockSkew = TimeSpan.Zero,
                AuthenticationType = AuthSchemes.Entra
            };

            // This scheme also sees every internal token. If Entra's signing
            // keys can't be fetched, fail this scheme only, instead of
            // returning a 500 for requests that use internal tokens.
            options.Events = new JwtBearerEvents
            {
                OnAuthenticationFailed = context =>
                {
                    context.Fail(context.Exception);
                    return Task.CompletedTask;
                }
            };
        });

        services.AddScoped<IAuthorizationHandler, QuoteOwnerHandler>();
        
        services.AddAuthorization(options =>
        {
            options.AddPolicy("can-delete-quote", policy =>
                RequireValidatedUser(policy)
                    .AddRequirements(new QuoteOwnerRequirement()));
            
            options.AddPolicy("can-edit-collections", policy =>
                RequireValidatedUser(policy)
                    .RequireAssertion(context =>
                        HasScope(context.User, "collections.write")));

            options.AddPolicy("can-edit-quotes", policy =>
                RequireValidatedUser(policy)
                    .RequireAssertion(context =>
                        HasScope(context.User, "quotes.write")));

            options.DefaultPolicy =
                RequireValidatedUser(new AuthorizationPolicyBuilder())
                    .Build();
        });
        
        return services;
    }

    // Base for every policy: authenticate with either scheme, and require
    // tokens issued by Entra to carry the app's "access_as_user" scope.
    private static AuthorizationPolicyBuilder RequireValidatedUser(
        AuthorizationPolicyBuilder policy) =>
        policy
            .AddAuthenticationSchemes(AuthSchemes.Internal, AuthSchemes.Entra)
            .RequireAuthenticatedUser()
            .RequireAssertion(context =>
                !IsEntraUser(context.User) ||
                HasScope(context.User, "access_as_user"));

    // AuthenticationType is set by the scheme that validated the token,
    // so it can't be forged through token contents.
    private static bool IsEntraUser(ClaimsPrincipal user) =>
        user.Identities.Any(identity =>
            identity.IsAuthenticated &&
            identity.AuthenticationType == AuthSchemes.Entra);

    // Internal tokens carry "scope"; Entra tokens carry "scp".
    private static bool HasScope(ClaimsPrincipal user, string scope) =>
        user.Claims
            .Where(claim => claim.Type == "scope" || claim.Type == "scp")
            .Any(claim => claim.Value
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Contains(scope));
}

public static class AuthSchemes
{
    public const string Internal = "InternalJwt";
    public const string Entra = "EntraJwt";
}
