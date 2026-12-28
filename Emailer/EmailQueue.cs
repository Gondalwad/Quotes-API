using System.Threading.Channels;

namespace QuotesApi.Emailer;

/// <summary>
/// Emails waiting to be sent. Requests add to it and EmailWorker drains it.
/// It lives in memory, so a crash loses what is waiting (see WHY.md).
/// </summary>
public sealed class EmailQueue
{
    // Bounded, so an email outage cannot use up the server's memory.
    public const int Capacity = 100;

    private readonly Channel<EmailMessage> _channel =
        Channel.CreateBounded<EmailMessage>(
            new BoundedChannelOptions(Capacity) { SingleReader = true });

    public int Count => _channel.Reader.Count;

    /// <summary>
    /// Adds an email without ever waiting. Returns false if the queue is
    /// full or the app is shutting down.
    /// </summary>
    public bool TryEnqueue(EmailMessage message) =>
        _channel.Writer.TryWrite(message);

    /// <summary>
    /// Emails in the order they were added. Ends when the queue is empty
    /// after <see cref="Complete"/>.
    /// </summary>
    public IAsyncEnumerable<EmailMessage> ReadAllAsync(
        CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);

    /// <summary>Accepts no more emails. Those already queued can still be read.</summary>
    public void Complete() => _channel.Writer.TryComplete();
}
