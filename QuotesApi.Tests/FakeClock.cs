namespace QuotesApi.Tests;
public class FakeClock : IClock
{
    public DateTimeOffset UtcNow =>
        new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
}