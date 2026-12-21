namespace QuotesApi.Features.Collections.Commands;

public enum CollectionCommandStatus
{
    Success,
    Invalid,   // a domain validation rule rejected the input
    NotFound,  // the collection, the quote or the item does not exist
    Forbidden, // the collection exists but is not the caller's
    Conflict   // a domain rule (duplicate quote, 50-item limit) was broken
}

/// <summary>
/// Outcome of a collection command, free of any HTTP types. The endpoints
/// translate it into a response.
/// </summary>
public sealed record CollectionCommandResult(
    CollectionCommandStatus Status,
    Collection? Collection = null,
    string? Error = null)
{
    public static CollectionCommandResult Success(Collection? collection = null) =>
        new(CollectionCommandStatus.Success, collection);

    public static CollectionCommandResult Invalid(string error) =>
        new(CollectionCommandStatus.Invalid, Error: error);

    public static CollectionCommandResult NotFound(string error) =>
        new(CollectionCommandStatus.NotFound, Error: error);

    public static CollectionCommandResult Forbidden() =>
        new(CollectionCommandStatus.Forbidden);

    public static CollectionCommandResult Conflict(string error) =>
        new(CollectionCommandStatus.Conflict, Error: error);

    public const string CollectionNotFound = "Collection not found.";

    public const string QuoteNotFound = "Quote not found.";
}
