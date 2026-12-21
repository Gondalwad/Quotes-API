namespace QuotesApi.Features.Collections.Commands;

public sealed record DeleteCollectionCommand(
    int CollectionId,
    CollectionOwner Owner);
