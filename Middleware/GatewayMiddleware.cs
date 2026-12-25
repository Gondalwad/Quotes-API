using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using QuotesApi.Extensions;

namespace QuotesApi.Middleware;

/// <summary>
/// When Gateway:Required is true, /api requests must come through the UI's
/// gateway. The gateway proves itself with its managed identity token in
/// X-Gateway-Authorization. The user's own token stays in Authorization and
/// is checked separately by the endpoint policies.
/// </summary>
public class GatewayMiddleware
{
    public const string HeaderName = "X-Gateway-Authorization";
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
        if (!_configuration.GetValue<bool>("Gateway:Required") ||
            !context.Request.Path.StartsWithSegments("/api") ||
            await IsGatewayAsync(context))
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
