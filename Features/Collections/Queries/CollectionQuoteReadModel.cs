namespace QuotesApi.Features.Collections.Queries;

// A quote inside a collection: the quote's data plus when it was added.
public sealed record CollectionQuoteReadModel(
    int QuoteId,
    string Author,
    string Text,
    DateTime AddedAt);
