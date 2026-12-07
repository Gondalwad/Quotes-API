// ICollectionRepository with GetById, Add, Update, Delete. EF-backed implementation that uses owned types for CollectionItem
// Added as part of AggregateRoot pattern
using QuotesApi.Models;

namespace QuotesApi.Repositories;

public interface ICollectionRepository
{
    Task<Collection?> GetByIdAsync(
        int id, CancellationToken cancellationToken);

    Task<Collection> AddAsync(
        Collection collection, CancellationToken cancellationToken);

    Task UpdateAsync(
        Collection collection, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(
        int id, CancellationToken cancellationToken);
}