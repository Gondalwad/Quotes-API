using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using QuotesApi.Data;
using QuotesApi.Models;

namespace Quotes.Tests.Integration;

/// <summary>
/// Checks the EF Core design-time setup without opening any connection:
/// the tools get a SQL Server context whose migrations live in the
/// QuotesApi assembly, and the model matches the migration snapshot.
/// </summary>
public class DesignTimeFactoryTests
{
    [Fact]
    public void CreateDbContext_UsesSqlServerAndTheAppsMigrations()
    {
        using var db = new QuotesDbContextDesignTimeFactory()
            .CreateDbContext([]);

        Assert.True(db.Database.IsSqlServer());
        Assert.Equal(
            new[]
            {
                "20261209131929_InitialSqlServer",
                "20261218113803_AddAuthorIndexAndMaxLength"
            },
            db.Database.GetMigrations());
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public void Model_QuoteAuthor_HasMaxLength100AndNonclusteredIndex()
    {
        using var db = new QuotesDbContextDesignTimeFactory()
            .CreateDbContext([]);

        // Index facets such as IsClustered are only kept in the design-time model.
        var model = db.GetService<IDesignTimeModel>().Model;
        var quote = model.FindEntityType(typeof(Quote))!;
        var author = quote.FindProperty(nameof(Quote.Author))!;
        var index = Assert.Single(quote.GetIndexes(),
            i => i.Properties.Single() == author);

        Assert.Equal(100, author.GetMaxLength());
        // Not marked clustered: SQL Server creates it as NONCLUSTERED.
        Assert.NotEqual(true, index.IsClustered());
    }
}
