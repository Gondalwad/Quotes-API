
using QuotesApi.Models;

namespace QuotesApi.Repositories;

public interface IQuoteRepository
{
    Task<List<Quote>> GetAllAsync(
        int page,
        int size,
        CancellationToken cancellationToken); // cancellation token for async operations

    Task<Quote?> GetByIdAsync(
        int id,
        CancellationToken cancellationToken); // cancellation token for async operations

    Task<Quote> AddAsync(
        Quote quote,
        CancellationToken cancellationToken); // cancellation token for async operations

    Task<bool> DeleteAsync(
        int id,
        CancellationToken cancellationToken); // cancellation token for async operations
}
