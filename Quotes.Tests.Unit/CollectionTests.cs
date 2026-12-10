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
        var collection = new Collection("My Quotes", "user1");

        var act = () => collection.Name = name;

        act.Should().Throw<ArgumentException>()
            .WithMessage("Name must be between 3 and 80 characters.");
        collection.Name.Should().Be("My Quotes");
    }

    [Fact]
    public void Rename_WithNameLongerThan80Characters_Throws()
    {
        var collection = new Collection("My Quotes", "user1");

        var act = () => collection.Name = new string('a', 81);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Rename_WithValidName_UpdatesName()
    {
        var collection = new Collection("My Quotes", "user1");

        collection.Name = new string('a', 80);

        collection.Name.Should().HaveLength(80);
    }

    [Fact]
    public void AddItem_WhenCollectionHas50Items_ThrowsAndDoesNotAdd()
    {
        var collection = new Collection("My Quotes", "user1");
        for (var quoteId = 1; quoteId <= 50; quoteId++)
        {
            collection.AddItem(quoteId, Clock);
        }

        var act = () => collection.AddItem(51, Clock);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Collection cannot contain more than 50 items.");
        collection.Items.Should().HaveCount(50);
    }
}
