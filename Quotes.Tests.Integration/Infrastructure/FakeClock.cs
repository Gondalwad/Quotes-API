namespace Quotes.Tests.Integration.Infrastructure;

/// <summary>
/// Controllable replacement for the app's IClock.
/// Starts at the real "now" so JWTs issued by the app are still valid
/// for the real-time JWT lifetime check, but can be moved forward to
/// simulate expiry of time-based domain rules (e.g. refresh tokens).
/// </summary>
public sealed class FakeClock : IClock
{
    private DateTimeOffset _utcNow = DateTimeOffset.UtcNow;

    public DateTimeOffset UtcNow => _utcNow;

    public void Advance(TimeSpan by) => _utcNow = _utcNow.Add(by);

    public void Set(DateTimeOffset value) => _utcNow = value;
}
