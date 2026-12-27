using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using QuotesApi.Options;

namespace QuotesApi.Extensions;

/// <summary>
/// Limits how often one client IP address can call the sign-in endpoints.
/// Limits are never per email: that would let anyone lock another user out
/// by sending wrong passwords for their address.
///
/// Counts are kept in memory. They reset on restart and are not shared, so
/// running more than one replica would need a shared store such as Redis.
/// </summary>
public static class RateLimitingExtensions
{
    // Policy names, used with RequireRateLimiting on the endpoints.
    public const string LoginPolicy = "login";
    public const string RegisterPolicy = "register";
    public const string RefreshPolicy = "refresh";

    public static IServiceCollection AddClientRateLimiting(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // A missing or zero limit fails at startup, not on the first login.
        services.AddOptions<RateLimitOptions>()
            .Bind(configuration.GetSection(RateLimitOptions.SectionName))
            .Validate(o => o.Login.IsValid && o.Register.IsValid && o.Refresh.IsValid,
                "RateLimiting: every rule needs a positive PermitLimit and Window.")
            .ValidateOnStart();

        // Behind Azure Container Apps the connection comes from its ingress,
        // which appends the caller's address to X-Forwarded-For. Only that
        // last entry can be trusted, because callers can send the others
        // themselves. ForwardLimit = 1 reads just the last one.
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
            options.ForwardLimit = 1;

            // The ingress has no fixed address to list here.
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
        });

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = WriteRejectionAsync;

            AddPolicy(options, LoginPolicy, limits => limits.Login);
            AddPolicy(options, RegisterPolicy, limits => limits.Register);
            AddPolicy(options, RefreshPolicy, limits => limits.Refresh);
        });

        return services;
    }

    // One counter per client address. Each policy counts separately, so
    // failed logins do not use up a client's refresh requests.
    private static void AddPolicy(
        RateLimiterOptions options,
        string name,
        Func<RateLimitOptions, RateLimitRule> selectRule)
    {
        options.AddPolicy(name, context =>
        {
            var rule = selectRule(context.RequestServices
                .GetRequiredService<IOptions<RateLimitOptions>>().Value);

            return RateLimitPartition.GetFixedWindowLimiter(
                GetClientKey(context.Connection.RemoteIpAddress),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = rule.PermitLimit,
                    Window = rule.Window,
                    QueueLimit = 0 // reject at once instead of waiting
                });
        });
    }

    /// <summary>
    /// The key a client is counted under. By now RemoteIpAddress is the
    /// real client: see ForwardedHeadersOptions above and GatewayMiddleware.
    /// </summary>
    public static string GetClientKey(IPAddress? address)
    {
        if (address is null)
            return "unknown";

        // ::ffff:203.0.113.7 is the same client as 203.0.113.7.
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address.ToString();

        // One IPv6 customer normally gets a whole /64 network, so counting
        // single addresses would let them switch address for every request.
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return $"{new IPAddress(bytes)}/64";
    }

    // 429 with Retry-After (seconds), in the API's usual error format.
    private static async ValueTask WriteRejectionAsync(
        OnRejectedContext context, CancellationToken cancellationToken)
    {
        var response = context.HttpContext.Response;

        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            response.Headers.RetryAfter = Math
                .Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
                .ToString(CultureInfo.InvariantCulture);
        }

        await response.WriteAsJsonAsync(
            new ProblemDetails
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Too Many Requests",
                Detail = "Too many attempts. Please wait and try again."
            },
            options: null,
            contentType: "application/problem+json",
            cancellationToken: cancellationToken);
    }
}
