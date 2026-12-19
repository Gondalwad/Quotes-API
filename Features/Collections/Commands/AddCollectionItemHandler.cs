using QuotesApi.Repositories;

namespace QuotesApi.Features.Collections.Commands;

public sealed class AddCollectionItemHandler
{
    private readonly ICollectionRepository _collections;
    private readonly IQuoteRepository _quotes;
    private readonly IClock _clock;

    public AddCollectionItemHandler(
        ICollectionRepository collections,
        IQuoteRepository quotes,
        IClock clock)
    {
        _collections = collections;
        _quotes = quotes;
        _clock = clock;
    }

    public async Task<CollectionCommandResult> HandleAsync(
        AddCollectionItemCommand command,
        CancellationToken cancellationToken)
    {
        // 1. Load the aggregate.
        var collection = await _collections.GetByIdAsync(
            command.CollectionId, cancellationToken);

        if (collection is null)
        {
            return CollectionCommandResult.NotFound(
                CollectionCommandResult.CollectionNotFound);
        }

        // 2. Only the owner (same subject AND issuer) may change it.
        if (!collection.IsOwnedBy(command.Owner.Subject, command.Owner.Issuer))
        {
            return CollectionCommandResult.Forbidden();
        }

        // 3. The quote must exist.
        var quote = await _quotes.GetByIdAsync(
            command.QuoteId, cancellationToken);

        if (quote is null)
        {
            return CollectionCommandResult.NotFound(
                CollectionCommandResult.QuoteNotFound);
        }

        // 4. Domain rules (no duplicates, at most 50 items) are enforced
        //    by the aggregate; AddedAt comes from the injected clock.
        try
        {
            collection.AddItem(command.QuoteId, _clock);
        }
        catch (InvalidOperationException ex)
        {
            return CollectionCommandResult.Conflict(ex.Message);
        }

        // 5. Persist.
        await _collections.UpdateAsync(collection, cancellationToken);

        return CollectionCommandResult.Success(collection);
    }
}
