
using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Repositories;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using QuotesApi.Services;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using QuotesApi.Authorization;
using Microsoft.Extensions.Options;
using QuotesApi.Options;
using QuotesApi.Features.Collections.Commands;
using QuotesApi.Features.Collections.Queries;
using QuotesApi.Middleware;
using QuotesApi.Emailer;
using QuotesApi.Messaging;
using Microsoft.Extensions.Caching.Hybrid;
using StackExchange.Redis;
namespace QuotesApi.Extensions;

public static class InfrastructureExtensions
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddDbContext<QuotesDbContext>(options =>
        {       
                // As moved the database provider configuration to appsettings, we directly use SqlServer here.
                // We removed sqlLite for simplicity and now only support SqlServer. Other I would have required to maintain two migration histories.
                options.UseQuotesSqlServer(
                configuration.GetConnectionString("DefaultConnection"));
            
        });

        services.AddScoped<IQuoteRepository, QuoteRepository>();
        services.AddScoped<ICollectionRepository, CollectionRepository>();

        // Collections (CQRS-lite): scoped, like the repositories and
        // DbContext they depend on.
        services.AddScoped<CreateCollectionHandler>();
        services.AddScoped<AddCollectionItemHandler>();
        services.AddScoped<RemoveCollectionItemHandler>();
        services.AddScoped<DeleteCollectionHandler>();
        services.AddScoped<GetMyCollectionsHandler>();
        services.AddScoped<GetCollectionDetailsHandler>();

        services.AddSingleton<IClock, SystemClock>(); // added singledton for IClock and SystemClock
        services.AddScoped<TokenService>();
        services.AddScoped<RefreshTokenValidator>();
        services.AddScoped<RefreshTokenCookie>();
        services.Configure<RefreshCookieOptions>(
            configuration.GetSection(RefreshCookieOptions.SectionName));
        // Deletes old refresh tokens in the background, once a day.
        services.AddScoped<RefreshTokenCleanup>();
        services.AddHostedService<RefreshTokenCleanupService>();

        // Publishes registrations to Service Bus; the email and audit
        // workers consume them in the background.
        services.AddEmailer(configuration);
        services.AddMessaging(configuration);

        // Caches the quote list: memory (L1), then Redis (L2), then the
        // database. HybridCache also has stampede protection: simultaneous
        // requests for the same missing key share one database query.
        // This is per instance. So is clearing: HybridCache reads a tag's
        // clear time from Redis only once, so another running instance can
        // keep using an old list from Redis until Expiration. The API runs
        // as one instance; solve this before raising scaleMaxReplicas.
        services.AddHybridCache(options =>
        {
            options.DefaultEntryOptions = new HybridCacheEntryOptions
            {
                LocalCacheExpiration = TimeSpan.FromMinutes(1), // L1: in memory
                Expiration = TimeSpan.FromMinutes(30)           // L2: Redis
            };
        });

        // HybridCache uses the registered distributed cache as its L2.
        // Without a connection string only L1 is used.
        var redisConnection = configuration["Redis:ConnectionString"];
        if (!string.IsNullOrWhiteSpace(redisConnection))
        {
            // If Redis is down the API must still start and answer from the
            // database, so commands fail at once instead of waiting.
            var redis = ConfigurationOptions.Parse(redisConnection);
            redis.AbortOnConnectFail = false;
            redis.ConnectTimeout = 1000;
            redis.AsyncTimeout = 1000;
            redis.BacklogPolicy = BacklogPolicy.FailFast;

            services.AddStackExchangeRedisCache(options =>
            {
                options.ConfigurationOptions = redis;
                // Change the version when QuoteResponse changes, so a new
                // release does not read entries in the old format.
                options.InstanceName = "quotes-api:v1:";
            });
        }

        // Typed "Jwt" section. Same as services.Configure<JwtOptions>(...),
        // plus validation that fails at startup instead of on first login.
        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .Validate(o => !string.IsNullOrWhiteSpace(o.Issuer) &&
                           !string.IsNullOrWhiteSpace(o.Audience),
                "Jwt:Issuer and Jwt:Audience are required.")
            .Validate(o => IsValidSigningKey(o.SigningKey),
                "Jwt:SigningKey must be a base64 key of at least 32 bytes " +
                "(set it with user-secrets or Key Vault, never appsettings).")
            .Validate(o => o.AccessTokenLifetime > TimeSpan.Zero &&
                           o.RefreshTokenLifetime > TimeSpan.Zero,
                "Jwt token lifetimes must be positive.")
            .Validate(o => o.RefreshTokenReuseGrace >= TimeSpan.Zero &&
                           o.RefreshTokenReuseGrace <= TimeSpan.FromMinutes(5),
                "Jwt:RefreshTokenReuseGrace must be between 0 and 5 minutes.")
            .ValidateOnStart();

    var tenantId = configuration["Entra:TenantId"];
    var clientId = configuration["Entra:ClientId"];

    var entraIssuer = $"https://login.microsoftonline.com/{tenantId}/v2.0";

    // Both schemes are registered and every policy lists both of them.
    // Each scheme fully validates the token (signature, issuer, audience,
    // lifetime) on its own, so nothing is read from the token before it
    // is validated.
    services.AddAuthentication(AuthSchemes.Internal)
        .AddJwtBearer(AuthSchemes.Internal)
        .AddJwtBearer(AuthSchemes.Entra, options =>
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

            if (configuration.GetValue<bool>("Entra:AllowAnyAccount"))
                options.AcceptAnyMicrosoftAccount();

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
        })
        // The UI gateway's managed identity (see GatewayMiddleware). Same
        // Entra app, but read from its own header. No policy lists this
        // scheme, so it never identifies a user. It always requires our own
        // directory: Entra:AllowAnyAccount is for users only.
        .AddJwtBearer(AuthSchemes.Gateway, options =>
        {
            options.Authority = entraIssuer;
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ValidIssuer = entraIssuer,
                ValidAudience = clientId,
                ClockSkew = TimeSpan.FromMinutes(1),
                AuthenticationType = AuthSchemes.Gateway
            };
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    const string prefix = "Bearer ";
                    var header = context.Request
                        .Headers[GatewayMiddleware.HeaderName].ToString();

                    // Without NoResult() the handler would fall back to
                    // the Authorization header.
                    if (header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        context.Token = header[prefix.Length..].Trim();
                    else
                        context.NoResult();

                    return Task.CompletedTask;
                },
                OnAuthenticationFailed = context =>
                {
                    context.Fail(context.Exception);
                    return Task.CompletedTask;
                }
            };
        });

        // Both schemes download Microsoft's signing keys. Every internal token
        // is also tried as an Entra token, so a slow Entra would delay those too.
        foreach (var scheme in new[] { AuthSchemes.Entra, AuthSchemes.Gateway })
        {
            services.AddOptions<JwtBearerOptions>(scheme)
                .Configure<IHttpClientFactory>((options, factory) =>
                    options.Backchannel = factory.CreateClient(
                        HttpResilienceExtensions.EntraKeysClient));
        }

        // The internal scheme reads its settings from JwtOptions when it is
        // first used, instead of reading raw configuration at startup.
        // JwtBearerOptions is cached for the app's lifetime, so IOptions
        // (not IOptionsSnapshot) is the right dependency here.
        services.AddOptions<JwtBearerOptions>(AuthSchemes.Internal)
            .Configure<IOptions<JwtOptions>>((options, jwtOptions) =>
            {
                var jwt = jwtOptions.Value;

                options.MapInboundClaims = false;
                options.TokenValidationParameters =
                    new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidateAudience = true,
                        ValidateLifetime = true,
                        ValidateIssuerSigningKey = true,

                        ValidIssuer = jwt.Issuer,
                        ValidAudience = jwt.Audience,

                        IssuerSigningKey = new SymmetricSecurityKey(
                            Convert.FromBase64String(jwt.SigningKey)),

                        ValidAlgorithms = new[]
                        {
                            SecurityAlgorithms.HmacSha256
                        },

                        ClockSkew = TimeSpan.Zero,

                        // Identifies which scheme validated the principal.
                        AuthenticationType = AuthSchemes.Internal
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

    private static bool IsValidSigningKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return false;

        var buffer = new byte[key.Length];
        return Convert.TryFromBase64String(key, buffer, out var length) &&
               length >= 32;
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
    public const string Gateway = "GatewayJwt";
}
