namespace QuotesApi.Features.Collections.Commands;

public sealed record AddCollectionItemCommand(
    int CollectionId,
    int QuoteId,
    CollectionOwner Owner);
