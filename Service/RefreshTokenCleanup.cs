using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;

namespace QuotesApi.Services;

/// <summary>Deletes refresh tokens that expired long ago.</summary>
public class RefreshTokenCleanup
{
    // Rotated tokens are kept for a while after they expire, because
    // seeing one again is how token theft is detected.
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    private readonly QuotesDbContext _context;
    private readonly IClock _clock;

    public RefreshTokenCleanup(QuotesDbContext context, IClock clock)
    {
        _context = context;
        _clock = clock;
    }

    /// <summary>
    /// Deletes tokens that expired before the retention period and returns
    /// how many were deleted.
    /// </summary>
    public Task<int> DeleteExpiredAsync(CancellationToken cancellationToken)
    {
        var cutoff = _clock.UtcNow.UtcDateTime - Retention;

        return _context.RefreshTokens
            .Where(t => t.ExpiresAt < cutoff)
            .ExecuteDeleteAsync(cancellationToken);
    }
}

/// <summary>Runs the cleanup shortly after startup, then once a day.</summary>
public class RefreshTokenCleanupService : BackgroundService
{
    // Keeps the cleanup from competing with the first requests.
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<RefreshTokenCleanupService> _logger;

    public RefreshTokenCleanupService(
        IServiceScopeFactory scopeFactory,
        ILogger<RefreshTokenCleanupService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(StartupDelay, stoppingToken);

        while (true)
        {
            try
            {
                // DbContext is scoped but this service is a singleton, so
                // every run needs its own scope.
                await using var scope = _scopeFactory.CreateAsyncScope();
                var deleted = await scope.ServiceProvider
                    .GetRequiredService<RefreshTokenCleanup>()
                    .DeleteExpiredAsync(stoppingToken);

                _logger.LogInformation(
                    "Deleted {Count} expired refresh token(s)", deleted);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // An unhandled exception here would stop the whole API.
                _logger.LogError(ex, "Refresh token cleanup failed");
            }

            await Task.Delay(Interval, stoppingToken);
        }
    }
}
