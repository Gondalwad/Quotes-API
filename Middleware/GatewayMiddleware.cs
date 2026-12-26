using System.Net;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using QuotesApi.Extensions;

namespace QuotesApi.Middleware;

/// <summary>
/// When Gateway:Required is true, /api requests must come through the UI's
/// gateway. The gateway proves itself with its managed identity token in
/// X-Gateway-Authorization. The user's own token stays in Authorization and
/// is checked separately by the endpoint policies.
///
/// The gateway also sends the user's IP address in X-Gateway-Client-IP. It
/// is used only when the gateway token is valid, whether or not the gateway
/// is required; from anyone else the header is ignored, so a caller cannot
/// pick the address it is rate limited under.
/// </summary>
public class GatewayMiddleware
{
    public const string HeaderName = "X-Gateway-Authorization";
    public const string ClientIpHeaderName = "X-Gateway-Client-IP";
    public const string RequiredRole = "Gateway.Invoke";

    private readonly RequestDelegate _next;
    private readonly IConfiguration _configuration;

    public GatewayMiddleware(
        RequestDelegate next,
        IConfiguration configuration)
    {
        _next = next;
        _configuration = configuration;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var isApiRequest = context.Request.Path.StartsWithSegments("/api");
        var isGateway = isApiRequest && await IsGatewayAsync(context);

        // Without this, every UI user would share the gateway's address and
        // so one rate limit. A missing or invalid value changes nothing.
        if (isGateway &&
            IPAddress.TryParse(
                context.Request.Headers[ClientIpHeaderName].ToString(),
                out var clientIp))
        {
            context.Connection.RemoteIpAddress = clientIp;
        }

        if (isGateway ||
            !isApiRequest ||
            !_configuration.GetValue<bool>("Gateway:Required"))
        {
            await _next(context);
            return;
        }

        // 403, not 401: the UI treats 401 as "the user's session expired".
        context.Response.StatusCode = StatusCodes.Status403Forbidden;

        await context.Response.WriteAsJsonAsync(
            new ProblemDetails
            {
                Status = StatusCodes.Status403Forbidden,
                Title = "Forbidden",
                Detail = "This API only accepts requests from its gateway."
            },
            options: null,
            contentType: "application/problem+json",
            cancellationToken: context.RequestAborted);
    }

    private static async Task<bool> IsGatewayAsync(HttpContext context)
    {
        var result = await context.AuthenticateAsync(AuthSchemes.Gateway);

        return result.Succeeded &&
               result.Principal.HasClaim("roles", RequiredRole);
    }
}
