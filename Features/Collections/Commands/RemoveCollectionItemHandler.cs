using QuotesApi.Repositories;

namespace QuotesApi.Features.Collections.Commands;

public sealed class RemoveCollectionItemHandler
{
    private readonly ICollectionRepository _collections;

    public RemoveCollectionItemHandler(ICollectionRepository collections)
    {
        _collections = collections;
    }

    public async Task<CollectionCommandResult> HandleAsync(
        RemoveCollectionItemCommand command,
        CancellationToken cancellationToken)
    {
        var collection = await _collections.GetByIdAsync(
            command.CollectionId, cancellationToken);

        if (collection is null)
        {
            return CollectionCommandResult.NotFound(
                CollectionCommandResult.CollectionNotFound);
        }

        if (!collection.IsOwnedBy(command.Owner.Subject, command.Owner.Issuer))
        {
            return CollectionCommandResult.Forbidden();
        }

        try
        {
            collection.RemoveItem(command.QuoteId);
        }
        catch (InvalidOperationException ex)
        {
            // The quote is not in this collection.
            return CollectionCommandResult.NotFound(ex.Message);
        }

        await _collections.UpdateAsync(collection, cancellationToken);

        return CollectionCommandResult.Success();
    }
}
