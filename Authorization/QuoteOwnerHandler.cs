using Microsoft.AspNetCore.Authorization;
using QuotesApi.Repositories;

namespace QuotesApi.Authorization;

public class QuoteOwnerHandler
    : AuthorizationHandler<QuoteOwnerRequirement, int>
{
    private readonly IQuoteRepository _repository;

    public QuoteOwnerHandler(IQuoteRepository repository)
    {
        _repository = repository;
    }

    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        QuoteOwnerRequirement requirement,
        int quoteId)
    {
        var quote = await _repository.GetByIdAsync(
            quoteId, CancellationToken.None);

        var userId = context.User.FindFirst("sub")?.Value;
        var issuer = context.User.FindFirst("iss")?.Value;

        if (quote != null &&
            !string.IsNullOrWhiteSpace(userId) &&
            !string.IsNullOrWhiteSpace(issuer) &&
            quote.OwnerId == userId &&
            quote.OwnerIssuer == issuer)
        {
            context.Succeed(requirement);
        }
    }
}