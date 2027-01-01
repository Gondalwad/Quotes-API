using QuotesApi.Data;
using QuotesApi.Messaging;

namespace Quotes.Tests.Unit;

public class RetryDelayTests
{
    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 15)]
    [InlineData(4, 135)]
    [InlineData(5, 240)]
    [InlineData(1000, 240)]
    public void Worker_WaitsLonger_UpToFourMinutes(int delivery, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds),
            UserRegisteredWorker.RetryWait(TimeSpan.FromSeconds(5), delivery));

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(7, 300)]
    [InlineData(5000, 300)]
    public void Outbox_WaitsLonger_UpToFiveMinutes(int failures, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), OutboxRelay.RetryDelay(failures));

    [Theory]
    [InlineData(40613, true)]  // database unavailable
    [InlineData(1205, true)]   // deadlock
    [InlineData(10054, false)] // dropped connection: it may have been saved
    [InlineData(-2, false)]    // timeout
    [InlineData(2627, false)]  // duplicate key
    public void Sql_RetriesOnlyWhenNothingWasSaved(int error, bool expected) =>
        Assert.Equal(expected, SafeSqlRetryStrategy.IsSafeToRetry(error));
}
