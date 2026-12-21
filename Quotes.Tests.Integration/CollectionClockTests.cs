using Quotes.Tests.Integration.Infrastructure;

namespace Quotes.Tests.Integration;

/// <summary>
/// Moved from the legacy QuotesApi.Tests project (UnitTest1.Test1).
/// Needs no database.
/// </summary>
public class CollectionClockTests
{
    [Fact]
    public void AddItem_SetsAddedAtFromTheClock()
    {
        var clock = new FakeClock();
        clock.Set(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero));

        var collection = new Collection("My Quotes", "user1", "issuer1");

        // Act
        collection.AddItem(1, clock);

        // Assert
        Assert.Equal(
            clock.UtcNow.UtcDateTime,
            collection.Items[0].AddedAt);
    }
}
