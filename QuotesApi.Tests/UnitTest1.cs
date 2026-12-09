namespace QuotesApi.Tests;

public class UnitTest1
{
    [Fact]
    public void Test1()
    {
        IClock clock = new QuotesApi.Tests.FakeClock();

        var collection = new Collection("My Quotes", "user1");

        // Act
        collection.AddItem(1, clock);

        // Assert
        Assert.Equal(
            clock.UtcNow.UtcDateTime,
            collection.Items[0].AddedAt);
    }
}
