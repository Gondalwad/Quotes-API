namespace QuotesApi.Features.Collections.Commands;

// The owner comes from the authenticated user, never from the request body.
public sealed record CreateCollectionCommand(
    string Name,
    CollectionOwner Owner);
