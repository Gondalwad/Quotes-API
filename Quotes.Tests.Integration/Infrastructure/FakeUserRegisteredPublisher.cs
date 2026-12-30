using System.Collections.Concurrent;
using QuotesApi.Messaging;

namespace Quotes.Tests.Integration.Infrastructure;

/// <summary>Keeps the events instead of sending them to Service Bus.</summary>
public sealed class FakeUserRegisteredPublisher : IUserRegisteredPublisher
{
    public ConcurrentQueue<UserRegistered> Published { get; } = new();

    public Exception? Failure { get; set; }

    public int FailedAttempts;

    public Task PublishAsync(
        UserRegistered registered, CancellationToken cancellationToken)
    {
        if (Failure is { } failure)
        {
            Interlocked.Increment(ref FailedAttempts);
            throw failure;
        }

        Published.Enqueue(registered);
        return Task.CompletedTask;
    }
}
