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
                "20261218113803_AddAuthorIndexAndMaxLength",
                "20261219064232_AddCollectionOwnerIssuer",
                "20261222124650_AddQuoteCreatedAt",
                "20261226170130_AddCollectionOwnerIndex",
                "20261229091222_AddServiceBusTables",
                "20261230065348_AddOutboxMessages",
                "20261231065310_AddQuoteIsDeleted"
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

    [Fact]
    public void Model_CollectionOwnerColumns_AreCaseSensitiveAndIssuerIsNullable()
    {
        using var db = new QuotesDbContextDesignTimeFactory()
            .CreateDbContext([]);

        // Collation is a design-time facet, like IsClustered above.
        var model = db.GetService<IDesignTimeModel>().Model;
        var collection = model.FindEntityType(typeof(Collection))!;
        var ownerId = collection.FindProperty(nameof(Collection.OwnerId))!;
        var ownerIssuer = collection.FindProperty(nameof(Collection.OwnerIssuer))!;

        Assert.Equal(QuotesDbContext.OwnerCollation, ownerId.GetCollation());
        Assert.Equal(QuotesDbContext.OwnerCollation, ownerIssuer.GetCollation());
        Assert.False(ownerId.IsNullable);
        // Legacy collections have no known issuer: nothing is backfilled.
        Assert.True(ownerIssuer.IsNullable);
    }
}
