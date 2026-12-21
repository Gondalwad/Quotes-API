using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Quotes.Tests.Integration.Infrastructure;
using QuotesApi.Data;

namespace Quotes.Tests.Integration;

/// <summary>
/// Collection ownership is the validated "sub" + "iss" pair from the
/// token. These run on real SQL Server so the owner filters are checked
/// under its collation rules, not just in C#.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class CollectionOwnershipTests : IntegrationTestBase
{
    public CollectionOwnershipTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    private const string WriteScope = "collections.write";
    private const string EntraWriteScope = "access_as_user collections.write";

    private async Task<int> CreateCollectionAsync(string name = "My Favourites")
    {
        var response = await Client.PostAsJsonAsync("/api/collections", new { name });

        response.EnsureSuccessStatusCode();
        return (await ReadJsonAsync(response)).GetProperty("id").GetInt32();
    }

    private Task<int> ItemCountAsync(int collectionId) =>
        WithDbAsync(db => db.Collections
            .Where(c => c.Id == collectionId)
            .SelectMany(c => c.Items)
            .CountAsync());

    private Task<bool> CollectionExistsAsync(int collectionId) =>
        WithDbAsync(db => db.Collections.AnyAsync(c => c.Id == collectionId));

    /// <summary>
    /// Every collection operation, as the current client identity, against
    /// a collection that is NOT theirs: all must be refused with 403 and
    /// leave the collection and its single item untouched.
    /// </summary>
    private async Task AssertCannotAccessAsync(int collectionId, int existingQuoteId, int otherQuoteId)
    {
        var details = await Client.GetAsync($"/api/collections/{collectionId}");
        var add = await Client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items", new { quoteId = otherQuoteId });
        var remove = await Client.DeleteAsync(
            $"/api/collections/{collectionId}/items/{existingQuoteId}");
        var delete = await Client.DeleteAsync($"/api/collections/{collectionId}");
        var list = await ReadJsonAsync(await Client.GetAsync("/api/collections"));

        Assert.Equal(HttpStatusCode.Forbidden, details.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, add.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, remove.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        Assert.DoesNotContain(list.EnumerateArray(),
            c => c.GetProperty("id").GetInt32() == collectionId);

        Assert.True(await CollectionExistsAsync(collectionId));
        Assert.Equal(1, await ItemCountAsync(collectionId));
    }

    // ---------- Create: ownership comes from the token ----------

    [Fact]
    public async Task Create_StoresSubjectAndIssuerFromToken()
    {
        Authorize(CreateToken(WriteScope, subject: "42"));

        var response = await Client.PostAsJsonAsync(
            "/api/collections", new { name = "My Favourites" });
        var body = await ReadJsonAsync(response);
        var id = body.GetProperty("id").GetInt32();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("42", body.GetProperty("ownerId").GetString());

        var stored = await WithDbAsync(db =>
            db.Collections.AsNoTracking().SingleAsync(c => c.Id == id));
        Assert.Equal("42", stored.OwnerId);
        Assert.Equal(QuotesApiFactory.Issuer, stored.OwnerIssuer);
    }

    [Fact]
    public async Task Create_WithEntraToken_StoresEntraIssuer()
    {
        Authorize(CreateEntraToken(EntraWriteScope, subject: "entra-42"));

        var id = await CreateCollectionAsync();

        var stored = await WithDbAsync(db =>
            db.Collections.AsNoTracking().SingleAsync(c => c.Id == id));
        Assert.Equal("entra-42", stored.OwnerId);
        Assert.Equal(QuotesApiFactory.EntraIssuer, stored.OwnerIssuer);
    }

    [Fact]
    public async Task Create_ClientSuppliedOwnership_IsIgnored()
    {
        Authorize(CreateToken(WriteScope, subject: "42"));

        var response = await Client.PostAsJsonAsync("/api/collections", new
        {
            name = "My Favourites",
            ownerId = "attacker",
            ownerIssuer = "https://evil.example"
        });
        var id = (await ReadJsonAsync(response)).GetProperty("id").GetInt32();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var stored = await WithDbAsync(db =>
            db.Collections.AsNoTracking().SingleAsync(c => c.Id == id));
        Assert.Equal("42", stored.OwnerId);
        Assert.Equal(QuotesApiFactory.Issuer, stored.OwnerIssuer);

        // And the "attacker" identity does not own it.
        Authorize(CreateToken(WriteScope, subject: "attacker"));
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Client.GetAsync($"/api/collections/{id}")).StatusCode);
    }

    // ---------- Owner vs non-owner ----------

    [Fact]
    public async Task Owner_CanAddAndRemoveItems()
    {
        var quoteId = await CreateQuoteViaApiAsync();
        Authorize(CreateToken(WriteScope, subject: "1"));
        var collectionId = await CreateCollectionAsync();

        var add = await Client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items", new { quoteId });
        Assert.Equal(HttpStatusCode.OK, add.StatusCode);
        Assert.Equal(1, await ItemCountAsync(collectionId));

        var remove = await Client.DeleteAsync(
            $"/api/collections/{collectionId}/items/{quoteId}");
        Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);
        Assert.Equal(0, await ItemCountAsync(collectionId));
    }

    [Fact]
    public async Task NonOwner_CannotReadAddRemoveOrDelete()
    {
        var quoteId = await CreateQuoteViaApiAsync();
        var otherQuoteId = await CreateQuoteViaApiAsync(text: "Another one.");
        Authorize(CreateToken(WriteScope, subject: "1"));
        var collectionId = await CreateCollectionAsync();
        await Client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items", new { quoteId });

        Authorize(CreateToken(WriteScope, subject: "2"));

        await AssertCannotAccessAsync(collectionId, quoteId, otherQuoteId);
    }

    [Fact]
    public async Task SameSubject_FromEntra_CannotAccessInternalUsersCollection()
    {
        var quoteId = await CreateQuoteViaApiAsync();
        var otherQuoteId = await CreateQuoteViaApiAsync(text: "Another one.");
        Authorize(CreateToken(WriteScope, subject: "1"));
        var collectionId = await CreateCollectionAsync();
        await Client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items", new { quoteId });

        // Same "sub" value, different (validated) issuer.
        Authorize(CreateEntraToken(EntraWriteScope, subject: "1"));

        await AssertCannotAccessAsync(collectionId, quoteId, otherQuoteId);
    }

    [Fact]
    public async Task SameSubject_FromInternalIssuer_CannotAccessEntraUsersCollection()
    {
        var quoteId = await CreateQuoteViaApiAsync();
        var otherQuoteId = await CreateQuoteViaApiAsync(text: "Another one.");
        Authorize(CreateEntraToken(EntraWriteScope, subject: "1"));
        var collectionId = await CreateCollectionAsync();
        await Client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items", new { quoteId });

        Authorize(CreateToken(WriteScope, subject: "1"));

        await AssertCannotAccessAsync(collectionId, quoteId, otherQuoteId);
    }

    // ---------- Collation: case-sensitive identifiers ----------

    [Fact]
    public async Task SubjectDifferingOnlyByCase_IsADifferentOwner()
    {
        var quoteId = await CreateQuoteViaApiAsync();
        var otherQuoteId = await CreateQuoteViaApiAsync(text: "Another one.");
        Authorize(CreateToken(WriteScope, subject: "user-abc"));
        var collectionId = await CreateCollectionAsync();
        await Client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items", new { quoteId });

        // The database's default collation is case-insensitive; the owner
        // columns must not be.
        Authorize(CreateToken(WriteScope, subject: "USER-ABC"));

        await AssertCannotAccessAsync(collectionId, quoteId, otherQuoteId);
    }

    [Fact]
    public async Task IssuerDifferingOnlyByCase_IsADifferentOwner()
    {
        // A validated token can't carry a differently-cased issuer, so the
        // row is seeded directly: same subject, issuer differs by case.
        var collectionId = await WithDbAsync(async db =>
        {
            var collection = new Collection(
                "Seeded", "1", QuotesApiFactory.Issuer.ToLowerInvariant());
            db.Collections.Add(collection);
            await db.SaveChangesAsync();
            return collection.Id;
        });
        Assert.NotEqual(QuotesApiFactory.Issuer, QuotesApiFactory.Issuer.ToLowerInvariant());

        Authorize(CreateToken(WriteScope, subject: "1"));

        var list = await ReadJsonAsync(await Client.GetAsync("/api/collections"));
        var details = await Client.GetAsync($"/api/collections/{collectionId}");

        Assert.Equal(0, list.GetArrayLength());
        Assert.Equal(HttpStatusCode.Forbidden, details.StatusCode);
    }

    [Fact]
    public async Task Schema_OwnerColumns_UseBinaryCollation_AndIssuerIsNullable()
    {
        var columns = await WithDbAsync(db =>
            db.Database.SqlQueryRaw<string>(
                "SELECT name + ':' + collation_name + ':' + " +
                "CAST(is_nullable AS nvarchar(1)) AS [Value] " +
                "FROM sys.columns " +
                "WHERE object_id = OBJECT_ID('dbo.Collections') " +
                "AND name IN ('OwnerId', 'OwnerIssuer')")
                .ToListAsync());

        Assert.Equal(
            new[]
            {
                $"OwnerId:{QuotesDbContext.OwnerCollation}:0",
                $"OwnerIssuer:{QuotesDbContext.OwnerCollation}:1"
            },
            columns.OrderBy(c => c));
    }

    // ---------- Legacy collections (no known issuer) ----------

    [Fact]
    public async Task LegacyCollection_WithUnknownIssuer_IsInaccessibleToItsSubject()
    {
        var quoteId = await CreateQuoteViaApiAsync();
        var otherQuoteId = await CreateQuoteViaApiAsync(text: "Another one.");

        // Shaped like a row created before OwnerIssuer existed.
        var collectionId = await WithDbAsync(async db =>
        {
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO Collections (Name, OwnerId) VALUES (N'Legacy', N'1')");
            var id = await db.Database.SqlQuery<int>(
                $"SELECT Id AS [Value] FROM Collections WHERE Name = N'Legacy'")
                .SingleAsync();
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO CollectionItems (CollectionId, QuoteId, AddedAt) VALUES ({id}, {quoteId}, SYSUTCDATETIME())");
            return id;
        });

        // Its subject, from either issuer, can't use it.
        Authorize(CreateToken(WriteScope, subject: "1"));
        await AssertCannotAccessAsync(collectionId, quoteId, otherQuoteId);

        Authorize(CreateEntraToken(EntraWriteScope, subject: "1"));
        await AssertCannotAccessAsync(collectionId, quoteId, otherQuoteId);

        // Nothing was assumed or backfilled.
        var issuerIsNull = await WithDbAsync(db =>
            db.Collections.Where(c => c.Id == collectionId)
                .Select(c => c.OwnerIssuer == null)
                .SingleAsync());
        Assert.True(issuerIsNull);
    }
}
