using Microsoft.Extensions.Options;

namespace QuotesApi.Emailer;

/// <summary>
/// Drains EmailQueue, one email at a time, away from the request thread.
///
/// Shutdown has two steps. First the queue is closed and the emails in it
/// are still sent. If that takes too long, stoppingToken is cancelled, which
/// stops the send in progress. The web server stops before this service, so
/// no request can add an email in between.
/// </summary>
public sealed class EmailWorker : BackgroundService
{
    public const int MaxAttempts = 3;

    // One unresponsive call must not hold up the emails behind it.
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(30);

    private readonly EmailQueue _queue;
    private readonly IEmailSender _sender;
    private readonly EmailOptions _options;
    private readonly ILogger<EmailWorker> _logger;

    public EmailWorker(
        EmailQueue queue,
        IEmailSender sender,
        IOptions<EmailOptions> options,
        ILogger<EmailWorker> logger)
    {
        _queue = queue;
        _sender = sender;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var sending = false;

        try
        {
            await foreach (var message in _queue.ReadAllAsync(stoppingToken))
            {
                sending = true;
                await SendWithRetriesAsync(message, stoppingToken);
                sending = false;
            }
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            var unsent = _queue.Count + (sending ? 1 : 0);

            if (unsent > 0)
            {
                _logger.LogWarning(
                    "Shutdown time ran out: {Count} queued email(s) not sent", unsent);
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // Step 1: accept nothing new, and let ExecuteAsync empty the queue.
        _queue.Complete();

        if (ExecuteTask is { } running)
        {
            // cancellationToken means the host itself has run out of time.
            await Task.WhenAny(
                running,
                Task.Delay(_options.ShutdownDrainTimeout, cancellationToken));
        }

        // Step 2: cancels stoppingToken and waits for ExecuteAsync to end.
        await base.StopAsync(cancellationToken);
    }

    // A failed email is logged and dropped, so it cannot block the others.
    // Addresses are personal data and stay out of our log messages.
    private async Task SendWithRetriesAsync(
        EmailMessage message, CancellationToken stoppingToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var timeout = CancellationTokenSource
                    .CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(SendTimeout);

                await _sender.SendAsync(message, timeout.Token);
                return;
            }
            // During a shutdown the exception goes to ExecuteAsync instead.
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                if (attempt == MaxAttempts)
                {
                    _logger.LogError(ex,
                        "Email '{Subject}' not sent after {Attempts} attempts",
                        message.Subject, attempt);
                    return;
                }

                _logger.LogWarning(ex,
                    "Email '{Subject}' failed on attempt {Attempt}, trying again",
                    message.Subject, attempt);
            }

            await Task.Delay(_options.RetryDelay * attempt, stoppingToken);
        }
    }
}
