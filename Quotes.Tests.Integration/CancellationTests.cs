namespace Quotes.Tests.Integration;

/// <summary>
/// Moved from the legacy QuotesApi.Tests project. Needs no database.
/// </summary>
public class CancellationTests
{
    [Fact]
    public async Task ShouldHonorCancellation()
    {
        using var cts = new CancellationTokenSource();

        var task = Task.Delay(5000, cts.Token);

        cts.CancelAfter(100);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await task);

        Assert.True(task.IsCanceled);
    }
}
