
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using QuotesApi.Data;
using QuotesApi.Extensions;
using QuotesApi.Models;

namespace QuotesApi.Repositories;

public class QuoteRepository : IQuoteRepository
{
    // Every cached page of the quote list has this tag, so one call clears
    // them all, whatever their page, size or filters.
    public const string ListCacheTag = "quotes";

    private readonly QuotesDbContext _context;
    private readonly HybridCache _cache;
    private readonly ILogger<QuoteRepository> _logger;

    public QuoteRepository(
        QuotesDbContext context,
        HybridCache cache,
        ILogger<QuoteRepository> logger)
    {
        _context = context;
        _cache = cache;
        _logger = logger;
    }

    // Same columns, ordering and OFFSET/FETCH paging as the SQL EF Core
    // generated for the original query, plus optional filters. Deleted
    // quotes are always left out: Dapper bypasses EF Core's query filter,
    // so the condition is repeated here. Of the optional filters, only the
    // filters in use are added, so each combination gets its own query plan
    // and an author filter can seek on IX_Quotes_Author. The SQL is built
    // from fixed fragments only; values are always parameters.
    public static string BuildGetAllSql(bool filterSearch, bool filterAuthor)
    {
        var conditions = new List<string> { "[q].[IsDeleted] = 0" };

        if (filterAuthor)
            conditions.Add("[q].[Author] = @Author");

        if (filterSearch)
        {
            conditions.Add(
                @"([q].[Author] LIKE @Pattern ESCAPE '\' " +
                @"OR [q].[Text] LIKE @Pattern ESCAPE '\')");
        }

        var where = "WHERE " + string.Join(" AND ", conditions);

        return $"""
            SELECT [q].[Id], [q].[Author], [q].[CreatedAt], [q].[IsDeleted], [q].[OwnerId], [q].[OwnerIssuer], [q].[Text]
            FROM [Quotes] AS [q]
            {where}
            ORDER BY [q].[Id]
            OFFSET @Offset ROWS FETCH NEXT @Size ROWS ONLY
            
            """;
    }

    // A blank search means no filter. Otherwise the term is trimmed and
    // LIKE's special characters (\ % _ [) are escaped so they match
    // literally: "100%" must not match "1000", and "%" must not match all.
    private static string? BuildSearchPattern(string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return null;

        var escaped = search.Trim()
            .Replace(@"\", @"\\")
            .Replace("%", @"\%")
            .Replace("_", @"\_")
            .Replace("[", @"\[");

        return $"%{escaped}%";
    }

    // First checks the cache. If the page is not there, reads it from the
    // database and stores it for the next request. QuoteResponse is what is
    // cached, so the owner columns are never stored in Redis.
    // Reading and clearing are both in this class on purpose: they must use
    // the same HybridCache object, or a change would not clear the lists.
    public async Task<List<QuoteResponse>> GetPageAsync(
        int page,
        int size,
        string? search,
        string? author,
        CancellationToken cancellationToken)
    {
        // Trimmed like the query is. Search comes last because it is the
        // only part that can contain "_", so no two keys can be equal.
        return await _cache.GetOrCreateAsync(
            $"quotes_{page}_{size}_{author?.Trim()}_{search?.Trim()}",
            async token =>
            {
                var quotes = await GetAllAsync(page, size, search, author, token);
                return quotes.Select(QuoteResponse.From).ToList();
            },
            tags: [ListCacheTag],
            cancellationToken: cancellationToken);
    }

    // Read with Dapper. Every other operation in this repository still
    // uses EF Core. The endpoint validates every argument before this is
    // called. A blank search or author means no filter.
    public async Task<List<Quote>> GetAllAsync(
        int page,
        int size,
        string? search,
        string? author,
        CancellationToken cancellationToken) // cancellation token for async operations
    {
        // The same connection string the DbContext was configured with
        // (ConnectionStrings:DefaultConnection), so Dapper and EF Core
        // always read the same database.
        var connectionString = _context.Database.GetConnectionString()
            ?? throw new InvalidOperationException(
                "The database connection string is not configured.");

        var pattern = BuildSearchPattern(search);
        var authorName = string.IsNullOrWhiteSpace(author) ? null : author.Trim();

        // Dapper does not use the DbContext's settings, so the retry and the
        // timeout are repeated here.
        return await _context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            var command = new CommandDefinition(
                BuildGetAllSql(pattern is not null, authorName is not null),
                new
                {
                    Offset = (page - 1) * size,
                    Size = size,
                    Pattern = pattern,
                    Author = authorName
                },
                commandTimeout: _context.Database.GetCommandTimeout(),
                cancellationToken: cancellationToken);

            // A pooled connection for this call only; disposing it returns it
            // to the pool, whether the query succeeds or throws.
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);

            var quotes = await connection.QueryAsync<Quote>(command);

            return quotes.AsList();
        });
    }

    public async Task<Quote?> GetByIdAsync(
        int id,
        CancellationToken cancellationToken)
    {
        return await _context.Quotes
            .AsNoTracking()
            .FirstOrDefaultAsync(
                q => q.Id == id,
                cancellationToken);
    }

    /// <summary>
    /// Adds a new quote to the database and returns the created quote.
    /// </summary>
    /// <param name="quote">The quote to add.</param>
    /// <param name="cancellationToken">Cancellation token for async operations.</param>
    /// <returns>The created quote.</returns>
    public async Task<Quote> AddAsync(
        Quote quote,
        CancellationToken cancellationToken) // cancellation token for async operations
    {
        await _context.Quotes.AddAsync(quote, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Created quote with ID {QuoteId}",
            quote.Id);

        await ClearListCacheAsync();

        return quote;
    }

    public async Task<bool> DeleteAsync(
        int id,
        CancellationToken cancellationToken) // cancellation token for async operations
    {
        // Soft delete: a single UPDATE, without loading the row first. The
        // query filter skips quotes that are already deleted, so of two
        // simultaneous deletes only one returns true.
        var deleted = await _context.Quotes
            .Where(q => q.Id == id)
            .ExecuteUpdateAsync(
                set => set.SetProperty(q => q.IsDeleted, true),
                cancellationToken);

        if (deleted == 0)
            return false;

        _logger.LogInformation(
            "Soft-deleted quote with ID {QuoteId}",
            id);

        await ClearListCacheAsync();

        return true;
    }

    // Called after the change is saved. It takes no cancellation token: if
    // the client disconnects now, the old lists must still be cleared.
    private async Task ClearListCacheAsync()
    {
        try
        {
            await _cache.RemoveByTagAsync(ListCacheTag);
        }
        catch (Exception ex)
        {
            // Redis is down. The change is already saved, so the request must
            // not fail. This instance's memory is cleared before Redis is
            // called; old lists in Redis stay until they expire.
            _logger.LogWarning(ex, "Could not clear the quote list cache in Redis");
        }
    }
}
