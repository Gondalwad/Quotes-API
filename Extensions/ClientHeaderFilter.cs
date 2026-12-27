using Microsoft.AspNetCore.Mvc;

namespace QuotesApi.Extensions;

/// <summary>
/// CSRF protection for endpoints that act on the refresh token cookie.
/// Browsers attach cookies by themselves, so another website could trigger
/// these requests. It cannot add this header, though: the browser first asks
/// the gateway (CORS preflight), which allows only the UI's address.
/// </summary>
public class ClientHeaderFilter : IEndpointFilter
{
    public const string HeaderName = "X-Quotes-Client";

    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (!string.IsNullOrWhiteSpace(
                context.HttpContext.Request.Headers[HeaderName].ToString()))
        {
            return await next(context);
        }

        return Results.Problem(new ProblemDetails
        {
            Status = StatusCodes.Status403Forbidden,
            Title = "Forbidden",
            Detail = $"The {HeaderName} header is required."
        });
    }
}
