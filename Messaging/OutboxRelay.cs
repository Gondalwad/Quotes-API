using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Services;

namespace QuotesApi.Messaging;

/// <summary>
/// Publishes the events that /register saved in OutboxMessages. An event that
/// cannot be published stays in the table and is tried again, also after a
/// restart.
///
/// It looks for events at startup, after each registration and after a failure.
/// It does not poll, because that would stop the serverless database from pausing.
///
/// If the app crashes after publishing but before saving SentAt, the event is
/// published twice. Both copies have the same MessageId, so the workers skip
/// the second one.
/// </summary>
public sealed class OutboxRelay(
    IServiceScopeFactory scopeFactory,
    IUserRegisteredPublisher publisher,
    ILogger<OutboxRelay> logger) : BackgroundService
{
    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(5);

    // Generous, because the first connection to Service Bus can be slow.
    private static readonly TimeSpan PublishTimeout = TimeSpan.FromSeconds(60);

    // Holds one signal at most: a single run publishes everything that waits.
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>Call after committing an event.</summary>
    public void Wake() => _wake.Writer.TryWrite(true);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failures = 0;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                while (await PublishNextAsync(stoppingToken)) failures = 0;
                failures = 0;
                await _wake.Reader.ReadAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "The outbox could not be published, trying again");
                await Task.Delay(RetryDelay(++failures), stoppingToken)
                    .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            catch (Exception)
            {
                return; // Shutting down: unsent events are still in the table.
            }
        }
    }

    /// <summary>Doubles with each failure in a row: 5 s, 10 s, 20 s, up to 5 minutes.</summary>
    public static TimeSpan RetryDelay(int failures) =>
        TimeSpan.FromSeconds(Math.Min(
            MaxRetryDelay.TotalSeconds,
            FirstRetryDelay.TotalSeconds * Math.Pow(2, failures - 1)));

    /// <summary>Returns false if nothing is waiting.</summary>
    private async Task<bool> PublishNextAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();

        // If the database fails after publishing, the retry publishes again:
        // the same harmless duplicate as after a crash.
        return await context.Database.CreateExecutionStrategy().ExecuteAsync(
            () => PublishInTransactionAsync(context, clock, cancellationToken));
    }

    private async Task<bool> PublishInTransactionAsync(
        QuotesDbContext context, IClock clock, CancellationToken cancellationToken)
    {
        context.ChangeTracker.Clear();

        await using var transaction =
            await context.Database.BeginTransactionAsync(cancellationToken);

        // UPDLOCK keeps the row for this relay until the commit. READPAST makes
        // a relay in another app instance skip it instead of waiting.
        var message = (await context.OutboxMessages
            .FromSql($"""
                SELECT TOP (1) * FROM OutboxMessages WITH (UPDLOCK, READPAST, ROWLOCK)
                WHERE SentAt IS NULL ORDER BY Id
                """)
            .ToListAsync(cancellationToken))
            .SingleOrDefault();

        if (message is null) return false;

        var registered = JsonSerializer.Deserialize<UserRegistered>(message.Payload)!;

        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(PublishTimeout);
        await publisher.PublishAsync(registered, timeout.Token);

        // Not cancellable: the event is out, so record it even at shutdown.
        message.SentAt = clock.UtcNow;
        await context.SaveChangesAsync(CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);
        return true;
    }
}
