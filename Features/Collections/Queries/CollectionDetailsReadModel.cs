namespace QuotesApi.Features.Collections.Queries;

// Body of GET /api/collections/{id}.
// QuoteCount always equals Quotes.Count: items whose quote no longer
// exists are left out of both.
public sealed record CollectionDetailsReadModel(
    int Id,
    string Name,
    int QuoteCount,
    IReadOnlyList<CollectionQuoteReadModel> Quotes);
