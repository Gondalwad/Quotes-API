using QuotesApi.Repositories;

namespace QuotesApi.Features.Collections.Commands;

public sealed class DeleteCollectionHandler
{
    private readonly ICollectionRepository _collections;

    public DeleteCollectionHandler(ICollectionRepository collections)
    {
        _collections = collections;
    }

    public async Task<CollectionCommandResult> HandleAsync(
        DeleteCollectionCommand command,
        CancellationToken cancellationToken)
    {
        var collection = await _collections.GetByIdAsync(
            command.CollectionId, cancellationToken);

        if (collection is null)
        {
            return CollectionCommandResult.NotFound(
                CollectionCommandResult.CollectionNotFound);
        }

        // Checks the issuer too, not just the subject.
        if (!collection.IsOwnedBy(command.Owner.Subject, command.Owner.Issuer))
        {
            return CollectionCommandResult.Forbidden();
        }

        // Owned CollectionItems are deleted with the collection.
        await _collections.DeleteAsync(collection, cancellationToken);

        return CollectionCommandResult.Success();
    }
}
