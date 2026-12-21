namespace QuotesApi.Features.Collections.Commands;

public sealed record RemoveCollectionItemCommand(
    int CollectionId,
    int QuoteId,
    CollectionOwner Owner);
