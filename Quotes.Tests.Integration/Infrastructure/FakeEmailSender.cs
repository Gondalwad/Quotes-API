using System.Collections.Concurrent;
using QuotesApi.Emailer;

namespace Quotes.Tests.Integration.Infrastructure;

/// <summary>Keeps the emails instead of sending them.</summary>
public sealed class FakeEmailSender : IEmailSender
{
    public ConcurrentQueue<EmailMessage> Sent { get; } = new();

    /// <summary>Runs before each email is kept, e.g. to wait or to fail.</summary>
    public Func<CancellationToken, Task> BeforeSend { get; set; } =
        _ => Task.CompletedTask;

    public async Task SendAsync(
        EmailMessage message, CancellationToken cancellationToken)
    {
        await BeforeSend(cancellationToken);
        Sent.Enqueue(message);
    }
}
