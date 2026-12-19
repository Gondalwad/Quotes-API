using FluentAssertions;
using NSubstitute;
using QuotesApi.Features.Collections;
using QuotesApi.Features.Collections.Commands;
using QuotesApi.Models;
using QuotesApi.Repositories;

public class CollectionCommandHandlerTests
{
    private const string Issuer = "https://issuer.example";

    private static readonly CollectionOwner Owner = new("user-1", Issuer);

    private readonly ICollectionRepository _collections =
        Substitute.For<ICollectionRepository>();

    private readonly IQuoteRepository _quotes =
        Substitute.For<IQuoteRepository>();

    private readonly IClock _clock = Substitute.For<IClock>();

    public CollectionCommandHandlerTests()
    {
        _clock.UtcNow.Returns(new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero));

        _collections.AddAsync(Arg.Any<Collection>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<Collection>());

        _quotes.GetByIdAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => new Quote { Id = call.Arg<int>(), Author = "A", Text = "T" });
    }

    private Collection GivenStoredCollection(
        int id = 7, string ownerId = "user-1", string ownerIssuer = Issuer)
    {
        var collection = new Collection("My Quotes", ownerId, ownerIssuer) { Id = id };
        _collections.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(collection);
        return collection;
    }

    // ---------- Create ----------

    [Fact]
    public async Task Create_SetsOwnerFromCommandOwner()
    {
        var sut = new CreateCollectionHandler(_collections);

        var result = await sut.HandleAsync(
            new CreateCollectionCommand("My Quotes", Owner), CancellationToken.None);

        result.Status.Should().Be(CollectionCommandStatus.Success);
        result.Collection!.OwnerId.Should().Be("user-1");
        result.Collection.OwnerIssuer.Should().Be(Issuer);
        await _collections.Received(1).AddAsync(
            Arg.Is<Collection>(c => c.OwnerId == "user-1" && c.OwnerIssuer == Issuer),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("   ")]
    public async Task Create_InvalidName_ReturnsInvalidAndDoesNotSave(string name)
    {
        var sut = new CreateCollectionHandler(_collections);

        var result = await sut.HandleAsync(
            new CreateCollectionCommand(name, Owner), CancellationToken.None);

        result.Status.Should().Be(CollectionCommandStatus.Invalid);
        result.Error.Should().NotBeNullOrWhiteSpace();
        await _collections.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    // ---------- AddItem ----------

    [Fact]
    public async Task AddItem_ByOwner_AddsItemWithInjectedClockAndSaves()
    {
        var collection = GivenStoredCollection();
        var sut = new AddCollectionItemHandler(_collections, _quotes, _clock);

        var result = await sut.HandleAsync(
            new AddCollectionItemCommand(7, 3, Owner), CancellationToken.None);

        result.Status.Should().Be(CollectionCommandStatus.Success);
        var item = collection.Items.Should().ContainSingle().Subject;
        item.QuoteId.Should().Be(3);
        item.AddedAt.Should().Be(_clock.UtcNow.UtcDateTime);
        await _collections.Received(1).UpdateAsync(collection, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddItem_MissingCollection_ReturnsNotFound()
    {
        var sut = new AddCollectionItemHandler(_collections, _quotes, _clock);

        var result = await sut.HandleAsync(
            new AddCollectionItemCommand(99, 3, Owner), CancellationToken.None);

        result.Status.Should().Be(CollectionCommandStatus.NotFound);
        result.Error.Should().Be(CollectionCommandResult.CollectionNotFound);
    }

    [Fact]
    public async Task AddItem_MissingQuote_ReturnsNotFoundAndDoesNotSave()
    {
        var collection = GivenStoredCollection();
        _quotes.GetByIdAsync(404, Arg.Any<CancellationToken>()).Returns((Quote?)null);
        var sut = new AddCollectionItemHandler(_collections, _quotes, _clock);

        var result = await sut.HandleAsync(
            new AddCollectionItemCommand(7, 404, Owner), CancellationToken.None);

        result.Status.Should().Be(CollectionCommandStatus.NotFound);
        result.Error.Should().Be(CollectionCommandResult.QuoteNotFound);
        collection.Items.Should().BeEmpty();
        await _collections.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
    }

    public static TheoryData<string, string> NonOwners => new()
    {
        { "user-2", Issuer },                       // different subject
        { "user-1", "https://other-issuer.example" }, // same subject, other issuer
        { "USER-1", Issuer }                        // subject differs only by case
    };

    [Theory]
    [MemberData(nameof(NonOwners))]
    public async Task AddItem_ByNonOwner_ReturnsForbiddenAndDoesNotChangeCollection(
        string subject, string issuer)
    {
        var collection = GivenStoredCollection();
        var sut = new AddCollectionItemHandler(_collections, _quotes, _clock);

        var result = await sut.HandleAsync(
            new AddCollectionItemCommand(7, 3, new CollectionOwner(subject, issuer)),
            CancellationToken.None);

        result.Status.Should().Be(CollectionCommandStatus.Forbidden);
        collection.Items.Should().BeEmpty();
        await _collections.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
    }

    [Fact]
    public async Task AddItem_DuplicateQuote_ReturnsConflictAndDoesNotSave()
    {
        var collection = GivenStoredCollection();
        collection.AddItem(3, _clock);
        var sut = new AddCollectionItemHandler(_collections, _quotes, _clock);

        var result = await sut.HandleAsync(
            new AddCollectionItemCommand(7, 3, Owner), CancellationToken.None);

        result.Status.Should().Be(CollectionCommandStatus.Conflict);
        result.Error.Should().Be("Quote already exists in the collection.");
        collection.Items.Should().HaveCount(1);
        await _collections.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
    }

    [Fact]
    public async Task AddItem_WhenCollectionHas50Items_ReturnsConflictAndDoesNotSave()
    {
        var collection = GivenStoredCollection();
        for (var quoteId = 1; quoteId <= 50; quoteId++)
        {
            collection.AddItem(quoteId, _clock);
        }
        var sut = new AddCollectionItemHandler(_collections, _quotes, _clock);

        var result = await sut.HandleAsync(
            new AddCollectionItemCommand(7, 51, Owner), CancellationToken.None);

        result.Status.Should().Be(CollectionCommandStatus.Conflict);
        result.Error.Should().Be("Collection cannot contain more than 50 items.");
        collection.Items.Should().HaveCount(50);
        await _collections.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
    }

    // ---------- RemoveItem ----------

    [Fact]
    public async Task RemoveItem_ByOwner_RemovesItemAndSaves()
    {
        var collection = GivenStoredCollection();
        collection.AddItem(3, _clock);
        var sut = new RemoveCollectionItemHandler(_collections);

        var result = await sut.HandleAsync(
            new RemoveCollectionItemCommand(7, 3, Owner), CancellationToken.None);

        result.Status.Should().Be(CollectionCommandStatus.Success);
        collection.Items.Should().BeEmpty();
        await _collections.Received(1).UpdateAsync(collection, Arg.Any<CancellationToken>());
    }

    [Theory]
    [MemberData(nameof(NonOwners))]
    public async Task RemoveItem_ByNonOwner_ReturnsForbiddenAndKeepsItem(
        string subject, string issuer)
    {
        var collection = GivenStoredCollection();
        collection.AddItem(3, _clock);
        var sut = new RemoveCollectionItemHandler(_collections);

        var result = await sut.HandleAsync(
            new RemoveCollectionItemCommand(7, 3, new CollectionOwner(subject, issuer)),
            CancellationToken.None);

        result.Status.Should().Be(CollectionCommandStatus.Forbidden);
        collection.Items.Should().ContainSingle();
        await _collections.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
    }

    [Fact]
    public async Task RemoveItem_NotInCollection_ReturnsNotFound()
    {
        GivenStoredCollection();
        var sut = new RemoveCollectionItemHandler(_collections);

        var result = await sut.HandleAsync(
            new RemoveCollectionItemCommand(7, 3, Owner), CancellationToken.None);

        result.Status.Should().Be(CollectionCommandStatus.NotFound);
        await _collections.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
    }

    // ---------- Delete ----------

    [Fact]
    public async Task Delete_ByOwner_DeletesCollection()
    {
        var collection = GivenStoredCollection();
        var sut = new DeleteCollectionHandler(_collections);

        var result = await sut.HandleAsync(
            new DeleteCollectionCommand(7, Owner), CancellationToken.None);

        result.Status.Should().Be(CollectionCommandStatus.Success);
        await _collections.Received(1).DeleteAsync(collection, Arg.Any<CancellationToken>());
    }

    [Theory]
    [MemberData(nameof(NonOwners))]
    public async Task Delete_ByNonOwner_ReturnsForbiddenAndDoesNotDelete(
        string subject, string issuer)
    {
        GivenStoredCollection();
        var sut = new DeleteCollectionHandler(_collections);

        var result = await sut.HandleAsync(
            new DeleteCollectionCommand(7, new CollectionOwner(subject, issuer)),
            CancellationToken.None);

        result.Status.Should().Be(CollectionCommandStatus.Forbidden);
        await _collections.DidNotReceiveWithAnyArgs().DeleteAsync(default!, default);
    }

    [Fact]
    public async Task Delete_MissingCollection_ReturnsNotFound()
    {
        var sut = new DeleteCollectionHandler(_collections);

        var result = await sut.HandleAsync(
            new DeleteCollectionCommand(99, Owner), CancellationToken.None);

        result.Status.Should().Be(CollectionCommandStatus.NotFound);
        await _collections.DidNotReceiveWithAnyArgs().DeleteAsync(default!, default);
    }
}
