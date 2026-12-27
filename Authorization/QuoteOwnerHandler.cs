using Microsoft.AspNetCore.Authorization;
using QuotesApi.Models;

namespace QuotesApi.Authorization;

// The endpoint has already loaded the quote, so it is passed in as the
// resource instead of being read from the database again.
public class QuoteOwnerHandler
    : AuthorizationHandler<QuoteOwnerRequirement, Quote>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        QuoteOwnerRequirement requirement,
        Quote quote)
    {
        var userId = context.User.FindFirst("sub")?.Value;
        var issuer = context.User.FindFirst("iss")?.Value;

        if (!string.IsNullOrWhiteSpace(userId) &&
            !string.IsNullOrWhiteSpace(issuer) &&
            quote.OwnerId == userId &&
            quote.OwnerIssuer == issuer)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}