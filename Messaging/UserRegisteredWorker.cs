using Azure;
using Azure.Messaging.ServiceBus;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Services;

namespace QuotesApi.Messaging;

/// <summary>
/// Reads one subscription with several competing consumers. Service Bus
/// locks each message for one consumer, here or in another app instance.
/// 
/// How it works:
/// Each message is locked for one consumer, which processes it and then either completes it, abandons it, or dead-letters it.
///
/// Each message ends in one of three ways:
///   completed      handled now, or already handled earlier (a duplicate)
///   abandoned      failed; delivered again until the subscription's maximum
///                  delivery count, then Service Bus moves it to the DLQ
///   dead-lettered  unreadable or refused, so trying again could never help
/// </summary>
public abstract class UserRegisteredWorker(
    ServiceBusClient client,
    IOptions<ServiceBusOptions> options,
    IServiceScopeFactory scopeFactory,
    ILogger logger) : BackgroundService
{
    public const string InvalidMessageReason = "InvalidMessage";
    public const string RejectedReason = "Rejected";

    // Azure drops a message's lock unless it is renewed. This covers the
    // work plus the longest wait below.
    private static readonly TimeSpan MaxLockRenewal = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MaxRetryWait = TimeSpan.FromMinutes(4);

    // A duplicate waits this long for the first copy's transaction, so it
    // must be longer than EmailWorker's SendTimeout.
    private static readonly TimeSpan DuplicateWait = TimeSpan.FromSeconds(30);

    private readonly ServiceBusOptions _options = options.Value;
    private readonly List<ServiceBusProcessor> _processors = [];

    // Cancelled only when the shutdown time has run out. The SDK's own token
    // is cancelled as soon as shutdown starts, which is too early for this.
    private readonly CancellationTokenSource _outOfTime = new();
    private Task? _stopping;

    protected abstract string SubscriptionName { get; }

    /// <summary>
    /// The work for one event. It runs in the same database transaction as
    /// the idempotency record; changes to the context are saved afterwards.
    /// </summary>
    protected abstract Task HandleAsync(
        UserRegistered registered,
        QuotesDbContext context,
        CancellationToken cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        for (var i = 0; i < _options.ConsumersPerSubscription; i++)
        {
            var processor = client.CreateProcessor(
                _options.TopicName, SubscriptionName, new ServiceBusProcessorOptions
                {
                    AutoCompleteMessages = false,
                    MaxConcurrentCalls = 1,
                    MaxAutoLockRenewalDuration = MaxLockRenewal,
                    Identifier = $"{SubscriptionName}-{Environment.MachineName}-{i + 1}"
                });

            processor.ProcessMessageAsync += ProcessAsync;
            processor.ProcessErrorAsync += LogErrorAsync;
            _processors.Add(processor);

            await processor.StartProcessingAsync(stoppingToken);
        }
    }

    // The host may ask more than once; every caller waits for the same stop.
    public override Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_processors)
            return _stopping ??= StopConsumersAsync(cancellationToken);
    }
    
    private async Task StopConsumersAsync(CancellationToken cancellationToken)
    {
        // Ends the start loop first, so that no consumer is added below.
        await base.StopAsync(cancellationToken);

        // Step 1: receive nothing new, and let current messages finish.
        var stopping = Task.WhenAll(
            _processors.Select(p => p.StopProcessingAsync(CancellationToken.None)));
        await Task.WhenAny(
            stopping, Task.Delay(_options.ShutdownTimeout, cancellationToken));

        // Step 2: cancel what is still running. It is not completed, so
        // Service Bus delivers it again and nothing is lost.
        if (!stopping.IsCompleted)
        {
            logger.LogWarning(
                "{Subscription}: shutdown time ran out, unfinished messages will be delivered again",
                SubscriptionName);
            await _outOfTime.CancelAsync();
        }

        await stopping;

        foreach (var processor in _processors)
            await processor.DisposeAsync();
    }

    public async Task ProcessAsync(ProcessMessageEventArgs args)
    {
        var message = args.Message;
        var registered = UserRegistered.TryParse(message.Body);

        if (registered is null || string.IsNullOrWhiteSpace(message.MessageId) ||
            message.MessageId.Length > ProcessedMessage.MaxMessageIdLength)
        {
            logger.LogError(
                "{Subscription}: {MessageId} is not a valid event, moved to the dead-letter queue",
                SubscriptionName, message.MessageId);
            await args.DeadLetterMessageAsync(
                message, InvalidMessageReason, "The message is not a valid UserRegistered event.");
            return;
        }

        try
        {
            var isNew = await HandleOnceAsync(message.MessageId, registered, _outOfTime.Token);

            logger.LogInformation(
                "{Subscription}: {MessageId} {Outcome} by {Consumer}",
                SubscriptionName, message.MessageId,
                isNew ? "handled" : "skipped as a duplicate", args.Identifier);
        }
        catch (RequestFailedException ex) when (ex.Status == 400)
        {
            logger.LogError(ex,
                "{Subscription}: {MessageId} was refused, moved to the dead-letter queue",
                SubscriptionName, message.MessageId);
            await args.DeadLetterMessageAsync(
                message, RejectedReason, "The service refused the request as invalid.");
            return;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "{Subscription}: {MessageId} failed on delivery {DeliveryCount}",
                SubscriptionName, message.MessageId, message.DeliveryCount);

            await WaitBeforeRetryAsync(message.DeliveryCount, args.CancellationToken);
            await args.AbandonMessageAsync(message);
            return;
        }

        await args.CompleteMessageAsync(message);
    }

    /// <summary>
    /// Returns false if this subscription already handled the message.
    ///
    /// The record is inserted before the work and committed after it. If two
    /// consumers have the same message, the second insert waits for the first
    /// transaction and then fails on the primary key. If the work fails, the
    /// record is rolled back, so the message can be tried again.
    /// </summary>
    private async Task<bool> HandleOnceAsync(
        string messageId, UserRegistered registered, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();
        context.Database.SetCommandTimeout(DuplicateWait);

        // A database retry repeats the work too, as a redelivery would.
        return await context.Database.CreateExecutionStrategy().ExecuteAsync(
            () => HandleInTransactionAsync(
                messageId, registered, context, clock, cancellationToken));
    }

    private async Task<bool> HandleInTransactionAsync(
        string messageId, UserRegistered registered,
        QuotesDbContext context, IClock clock, CancellationToken cancellationToken)
    {
        context.ChangeTracker.Clear();

        await using var transaction =
            await context.Database.BeginTransactionAsync(cancellationToken);

        context.ProcessedMessages.Add(new ProcessedMessage
        {
            MessageId = messageId,
            Consumer = SubscriptionName,
            ProcessedAt = clock.UtcNow
        });

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueKeyViolation())
        {
            return false;
        }

        await HandleAsync(registered, context, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Three times longer after each delivery, up to 4 minutes. With the
    /// default 5 seconds, 10 deliveries cover an outage of about 20 minutes.
    /// </summary>
    public static TimeSpan RetryWait(TimeSpan first, int deliveryCount) =>
        TimeSpan.FromSeconds(Math.Min(
            MaxRetryWait.TotalSeconds,
            first.TotalSeconds * Math.Pow(3, deliveryCount - 1)));

    // Abandoned messages come back at once, so a short outage would use up
    // every attempt. The SDK keeps the message locked during this wait.
    private async Task WaitBeforeRetryAsync(int deliveryCount, CancellationToken stopping)
    {
        try
        {
            await Task.Delay(RetryWait(_options.RetryDelay, deliveryCount), stopping);
        }
        catch (OperationCanceledException)
        {
            // Shutting down: give the message back now.
        }
    }

    // Connection problems. The processor keeps trying by itself.
    private Task LogErrorAsync(ProcessErrorEventArgs args)
    {
        logger.LogError(args.Exception,
            "{Subscription}: Service Bus error during {Source}",
            SubscriptionName, args.ErrorSource);
        return Task.CompletedTask;
    }

    public override void Dispose()
    {
        _outOfTime.Dispose();
        base.Dispose();
    }
}
