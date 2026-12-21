using FluentAssertions;

public class CollectionTests
{
    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow { get; } =
            new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    private static readonly IClock Clock = new FixedClock();

    [Theory]
    [InlineData("ab")]
    [InlineData("   ")]
    [InlineData("")]
    public void Rename_WithInvalidName_ThrowsAndKeepsOldName(string name)
    {
        var collection = new Collection("My Quotes", "user1", "issuer1");

        var act = () => collection.Name = name;

        act.Should().Throw<ArgumentException>()
            .WithMessage("Name must be between 3 and 80 characters.");
        collection.Name.Should().Be("My Quotes");
    }

    [Fact]
    public void Rename_WithNameLongerThan80Characters_Throws()
    {
        var collection = new Collection("My Quotes", "user1", "issuer1");

        var act = () => collection.Name = new string('a', 81);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Rename_WithValidName_UpdatesName()
    {
        var collection = new Collection("My Quotes", "user1", "issuer1");

        collection.Name = new string('a', 80);

        collection.Name.Should().HaveLength(80);
    }

    [Fact]
    public void AddItem_WhenCollectionHas50Items_ThrowsAndDoesNotAdd()
    {
        var collection = new Collection("My Quotes", "user1", "issuer1");
        for (var quoteId = 1; quoteId <= 50; quoteId++)
        {
            collection.AddItem(quoteId, Clock);
        }

        var act = () => collection.AddItem(51, Clock);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Collection cannot contain more than 50 items.");
        collection.Items.Should().HaveCount(50);
    }

    [Fact]
    public void AddItem_DuplicateQuote_ThrowsAndDoesNotAdd()
    {
        var collection = new Collection("My Quotes", "user1", "issuer1");
        collection.AddItem(1, Clock);

        var act = () => collection.AddItem(1, Clock);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Quote already exists in the collection.");
        collection.Items.Should().HaveCount(1);
    }

    [Fact]
    public void Constructor_SetsOwnerIdAndIssuer()
    {
        var collection = new Collection("My Quotes", "user1", "issuer1");

        collection.OwnerId.Should().Be("user1");
        collection.OwnerIssuer.Should().Be("issuer1");
    }

    [Theory]
    [InlineData("", "issuer1")]
    [InlineData("   ", "issuer1")]
    [InlineData("user1", "")]
    [InlineData("user1", "   ")]
    public void Constructor_WithoutOwnerIdOrIssuer_Throws(string ownerId, string ownerIssuer)
    {
        var act = () => new Collection("My Quotes", ownerId, ownerIssuer);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void OwnershipProperties_HaveNoPublicSetter()
    {
        typeof(Collection).GetProperty(nameof(Collection.OwnerId))!
            .SetMethod!.IsPublic.Should().BeFalse();
        typeof(Collection).GetProperty(nameof(Collection.OwnerIssuer))!
            .SetMethod!.IsPublic.Should().BeFalse();
    }

    [Theory]
    [InlineData("user1", "issuer1", true)]
    [InlineData("user2", "issuer1", false)]
    [InlineData("user1", "issuer2", false)]
    [InlineData("USER1", "issuer1", false)]
    [InlineData("user1", "ISSUER1", false)]
    public void IsOwnedBy_RequiresExactSubjectAndIssuer(
        string ownerId, string ownerIssuer, bool expected)
    {
        var collection = new Collection("My Quotes", "user1", "issuer1");

        collection.IsOwnedBy(ownerId, ownerIssuer).Should().Be(expected);
    }
}
