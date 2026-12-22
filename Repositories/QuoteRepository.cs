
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

    // Handwritten equivalent of the SQL EF Core generated for the original
    // AsNoTracking().OrderBy(Id).Skip().Take() query: same columns, same
    // ordering, same OFFSET/FETCH paging. Values are always parameters.
    public const string GetAllSql = """
            SELECT Id, Author, OwnerId, OwnerIssuer, Text
            FROM Quotes
            WHERE (
                @Search IS NULL
                OR Author LIKE '%' + @Search + '%'
                OR Text LIKE '%' + @Search + '%'
            )
            ORDER BY Id
            OFFSET @Offset ROWS
            FETCH NEXT @Size ROWS ONLY;
        """;

    // Read with Dapper. Every other operation in this repository still
    // uses EF Core. page and size are validated by the endpoint
    // (PaginationValidator) before this is called.
    public async Task<List<Quote>> GetAllAsync(
        int page,
        int size,
        string? search,
        CancellationToken cancellationToken) // cancellation token for async operations
    {
        // The same connection string the DbContext was configured with
        // (ConnectionStrings:DefaultConnection), so Dapper and EF Core
        // always read the same database.
        var connectionString = _context.Database.GetConnectionString()
            ?? throw new InvalidOperationException(
                "The database connection string is not configured.");

        var command = new CommandDefinition(
            GetAllSql,
            new
            {
                Offset = (page - 1) * size,
                Size = size,
                Search = search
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
        var quote = await _context.Quotes
            .FirstOrDefaultAsync(
                q => q.Id == id,
                cancellationToken);

        if (quote is null)
            return false;

        _context.Quotes.Remove(quote);
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Deleted quote with ID {QuoteId}",
            id);

        return true;
    }
}
