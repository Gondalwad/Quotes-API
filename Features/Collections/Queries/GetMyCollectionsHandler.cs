using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;

namespace QuotesApi.Features.Collections.Queries;

public sealed record GetMyCollectionsQuery(CollectionOwner Owner);

public sealed class GetMyCollectionsHandler
{
    private readonly QuotesDbContext _db;

    public GetMyCollectionsHandler(QuotesDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<CollectionSummaryReadModel>> HandleAsync(
        GetMyCollectionsQuery query,
        CancellationToken cancellationToken)
    {
        var owner = query.Owner;

        // One SQL statement: the owner filter and the item count run in
        // the database, and only Id, Name and the count are returned.
        // Legacy rows (OwnerIssuer IS NULL) never match.
        return await _db.Collections
            .AsNoTracking()
            .Where(c => c.OwnerId == owner.Subject &&
                        c.OwnerIssuer == owner.Issuer)
            .OrderBy(c => c.Id)
            .Select(c => new CollectionSummaryReadModel(
                c.Id,
                c.Name,
                // CollectionItem has no Quote navigation, so the quote
                // is matched by id. Items whose quote was deleted are
                // not counted, matching the details read model.
                c.Items.Count(item =>
                    _db.Quotes.Any(q => q.Id == item.QuoteId))))
            .ToListAsync(cancellationToken);
    }
}
