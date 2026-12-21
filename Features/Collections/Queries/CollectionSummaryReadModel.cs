namespace QuotesApi.Features.Collections.Queries;

// One row of GET /api/collections.
public sealed record CollectionSummaryReadModel(
    int Id,
    string Name,
    int QuoteCount);
