using QuotesApi.Repositories;

namespace QuotesApi.Features.Collections.Commands;

public sealed class CreateCollectionHandler
{
    private readonly ICollectionRepository _repository;

    public CreateCollectionHandler(ICollectionRepository repository)
    {
        _repository = repository;
    }

    public async Task<CollectionCommandResult> HandleAsync(
        CreateCollectionCommand command,
        CancellationToken cancellationToken)
    {
        Collection collection;

        try
        {
            // Name rules live in the Collection aggregate.
            collection = new Collection(
                command.Name,
                command.Owner.Subject,
                command.Owner.Issuer);
        }
        catch (ArgumentException ex)
        {
            return CollectionCommandResult.Invalid(ex.Message);
        }

        await _repository.AddAsync(collection, cancellationToken);

        return CollectionCommandResult.Success(collection);
    }
}
