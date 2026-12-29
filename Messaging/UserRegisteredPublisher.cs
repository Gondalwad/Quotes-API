using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Options;

namespace QuotesApi.Messaging;

public interface IUserRegisteredPublisher
{
    /// <summary>
    /// Cancelling stops the wait, not the sending, so the event may still
    /// arrive afterwards.
    /// </summary>
    Task PublishAsync(UserRegistered registered, CancellationToken cancellationToken);
}

/// <summary>Sends the event to the topic. Service Bus copies it to each subscription.</summary>
public sealed class UserRegisteredPublisher(
    ServiceBusClient client,
    IOptions<ServiceBusOptions> options,
    ILogger<UserRegisteredPublisher> logger)
    : IUserRegisteredPublisher, IAsyncDisposable
{
    private readonly ServiceBusSender _sender =
        client.CreateSender(options.Value.TopicName);

    public async Task PublishAsync(
        UserRegistered registered, CancellationToken cancellationToken)
    {
        // The SDK reacts late to its token while it is still connecting, which
        // can take many seconds the first time. WaitAsync returns on time.
        var sending = _sender.SendMessageAsync(
            registered.ToMessage(), CancellationToken.None);

        try
        {
            await sending.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (!sending.IsCompleted)
        {
            _ = LogLateFailureAsync(sending, registered.MessageId);
            throw;
        }
    }

    private async Task LogLateFailureAsync(Task sending, string messageId)
    {
        try
        {
            await sending;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{MessageId} was not published", messageId);
        }
    }

    public ValueTask DisposeAsync() => _sender.DisposeAsync();
}

/// <summary>Used when Service Bus is not configured: logs instead of publishing.</summary>
public sealed class NullUserRegisteredPublisher(
    ILogger<NullUserRegisteredPublisher> logger) : IUserRegisteredPublisher
{
    public Task PublishAsync(
        UserRegistered registered, CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "Service Bus is not configured, so {MessageId} was not published",
            registered.MessageId);

        return Task.CompletedTask;
    }
}
