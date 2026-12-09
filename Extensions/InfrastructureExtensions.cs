
using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Repositories;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using QuotesApi.Services;
using System.IdentityModel.Tokens.Jwt;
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
    
    services.AddAuthentication(
        "DynamicJwt")
        .AddJwtBearer("InternalJwt", options =>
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

                    ClockSkew = TimeSpan.Zero
                };
        }).AddJwtBearer("EntraJwt", options =>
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
                ClockSkew = TimeSpan.Zero
            };
        }).AddPolicyScheme("DynamicJwt", "JWT Selector", options =>
        {
            options.ForwardDefaultSelector = context =>
            {
                var authorization =
                    context.Request.Headers.Authorization.ToString();

                if (authorization.StartsWith(
                    "Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    var token = authorization.Substring(7).Trim();
                    var handler = new JwtSecurityTokenHandler();

                    if (handler.CanReadToken(token))
                    {
                        var jwt = handler.ReadJwtToken(token);

                        if (jwt.Issuer == entraIssuer)
                            return "EntraJwt";
                    }
                }

                return "InternalJwt";
            };
        });

        services.AddScoped<IAuthorizationHandler, QuoteOwnerHandler>();
        
        services.AddAuthorization(options =>
        {
            options.AddPolicy("can-delete-quote", policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.AddRequirements(new QuoteOwnerRequirement());
            });
            
            options.AddPolicy("can-edit-collections", policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.RequireAssertion(context =>
                    context.User.Claims
                        .Where(claim => claim.Type == "scope" ||
                                        claim.Type == "scp")
                        .Any(claim => claim.Value
                            .Split(' ')
                            .Contains("collections.write")));
            });

            options.DefaultPolicy =
                new Microsoft.AspNetCore.Authorization
                    .AuthorizationPolicyBuilder("DynamicJwt")
                    .RequireAuthenticatedUser()
                    .RequireAssertion(context =>
                    {
                        if (context.User.FindFirst("iss")?.Value == entraIssuer)
                        {
                            return context.User.FindAll("scp")
                                .Any(claim => claim.Value
                                    .Split(' ')
                                    .Contains("access_as_user"));
                        }

                        return true;
                    })
                    .Build();
                    // Add custom policies below
                    options.AddPolicy("can-edit-quotes", policy =>
                    {
                        policy.RequireAuthenticatedUser();

                        policy.RequireAssertion(context =>
                            context.User.Claims
                                .Where(claim => claim.Type == "scope" ||
                                                claim.Type == "scp")
                                .Any(claim => claim.Value
                                    .Split(' ')
                                    .Contains("quotes.write")));
                    });
        });
        
        return services;
    }
    
    
}
