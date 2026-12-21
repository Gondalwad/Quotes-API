using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;

namespace QuotesApi.Features.Collections.Queries;

public sealed record GetCollectionDetailsQuery(
    int CollectionId,
    CollectionOwner Owner);

public enum CollectionQueryStatus
{
    Found,
    NotFound,
    Forbidden
}

public sealed record GetCollectionDetailsResult(
    CollectionQueryStatus Status,
    CollectionDetailsReadModel? Collection = null);

public sealed class GetCollectionDetailsHandler
{
    private readonly QuotesDbContext _db;

    public GetCollectionDetailsHandler(QuotesDbContext db)
    {
        _db = db;
    }

    public async Task<GetCollectionDetailsResult> HandleAsync(
        GetCollectionDetailsQuery query,
        CancellationToken cancellationToken)
    {
        var owner = query.Owner;

        // One SQL statement, filtered by id AND owner, so another user's
        // quotes are never read. CollectionItem is an owned type with no
        // Quote navigation, so items are joined to Quotes by QuoteId.
        // The inner join drops items whose quote has been deleted.
        var collection = await _db.Collections
            .AsNoTracking()
            .Where(c => c.Id == query.CollectionId &&
                        c.OwnerId == owner.Subject &&
                        c.OwnerIssuer == owner.Issuer)
            .Select(c => new
            {
                c.Id,
                c.Name,
                Quotes = c.Items
                    .Join(_db.Quotes,
                        item => item.QuoteId,
                        quote => quote.Id,
                        (item, quote) => new
                        {
                            quote.Id,
                            quote.Author,
                            quote.Text,
                            item.AddedAt
                        })
                    .OrderBy(x => x.AddedAt)
                    .ThenBy(x => x.Id)
                    .Select(x => new CollectionQuoteReadModel(
                        x.Id, x.Author, x.Text, x.AddedAt))
                    .ToList()
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (collection is not null)
        {
            return new GetCollectionDetailsResult(
                CollectionQueryStatus.Found,
                new CollectionDetailsReadModel(
                    collection.Id,
                    collection.Name,
                    collection.Quotes.Count,
                    collection.Quotes));
        }

        // Not returned: either it doesn't exist or it isn't the caller's
        // (including legacy collections with no issuer). Same 404/403
        // convention as the commands.
        var exists = await _db.Collections
            .AnyAsync(c => c.Id == query.CollectionId, cancellationToken);

        return new GetCollectionDetailsResult(
            exists ? CollectionQueryStatus.Forbidden : CollectionQueryStatus.NotFound);
    }
}
