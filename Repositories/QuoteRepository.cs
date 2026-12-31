
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Models;

namespace QuotesApi.Repositories;

public class QuoteRepository : IQuoteRepository
{
    private readonly QuotesDbContext _context;
    private readonly ILogger<QuoteRepository> _logger;

    public QuoteRepository(
        QuotesDbContext context,
        ILogger<QuoteRepository> logger)
    {
        _context = context;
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

        var command = new CommandDefinition(
            BuildGetAllSql(pattern is not null, authorName is not null),
            new
            {
                Offset = (page - 1) * size,
                Size = size,
                Pattern = pattern,
                Author = authorName
            },
            cancellationToken: cancellationToken);

        // A pooled connection for this call only; disposing it returns it
        // to the pool, whether the query succeeds or throws.
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        var quotes = await connection.QueryAsync<Quote>(command);

        return quotes.AsList();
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

    public async Task<Quote> AddAsync(
        Quote quote,
        CancellationToken cancellationToken) // cancellation token for async operations
    {
        await _context.Quotes.AddAsync(quote, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Created quote with ID {QuoteId}",
            quote.Id);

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

        return true;
    }
}
