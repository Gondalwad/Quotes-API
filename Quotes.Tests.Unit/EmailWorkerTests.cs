using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QuotesApi.Emailer;

namespace Quotes.Tests.Unit;

public class EmailWorkerTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly EmailQueue _queue = new();
    private readonly StubSender _sender = new();
    private readonly ListLogger _logger = new();

    private EmailWorker CreateWorker(TimeSpan? drainTimeout = null) =>
        new(_queue, _sender,
            Microsoft.Extensions.Options.Options.Create(new EmailOptions
            {
                RetryDelay = TimeSpan.Zero,
                ShutdownDrainTimeout = drainTimeout ?? Patience
            }),
            _logger);

    private static EmailMessage Message(string subject) =>
        new("user@example.com", subject, "<p>Hi</p>", "Hi");

    [Fact]
    public async Task Stop_SendsEverythingStillInTheQueue_InOrder()
    {
        using var worker = CreateWorker();
        var release = new TaskCompletionSource();
        _sender.OnSend = (_, _) => release.Task;
        foreach (var subject in new[] { "1", "2", "3" })
            Assert.True(_queue.TryEnqueue(Message(subject)));

        await worker.StartAsync(CancellationToken.None);
        await _sender.FirstCall.WaitAsync(Patience);

        // Shutdown begins while the first email is still being sent.
        var stopping = worker.StopAsync(CancellationToken.None);
        Assert.False(stopping.IsCompleted);
        Assert.False(_queue.TryEnqueue(Message("too late")));

        release.SetResult();
        await stopping.WaitAsync(Patience);

        Assert.Equal(new[] { "1", "2", "3" }, _sender.Sent);
    }

    [Fact]
    public async Task Stop_CancelsTheSend_WhenTheDrainTimeRunsOut()
    {
        using var worker = CreateWorker(TimeSpan.FromMilliseconds(50));
        _sender.OnSend = (_, token) => Task.Delay(Timeout.Infinite, token);
        _queue.TryEnqueue(Message("stuck"));
        _queue.TryEnqueue(Message("waiting"));

        await worker.StartAsync(CancellationToken.None);
        await _sender.FirstCall.WaitAsync(Patience);
        await worker.StopAsync(CancellationToken.None).WaitAsync(Patience);

        Assert.True(worker.ExecuteTask!.IsCompletedSuccessfully);
        Assert.Empty(_sender.Sent);
        Assert.Contains(_logger.Messages, m => m.Contains("2 queued email(s) not sent"));
    }

    [Fact]
    public async Task Stop_DoesNotWaitForTheDrain_WhenTheHostIsOutOfTime()
    {
        using var worker = CreateWorker(TimeSpan.FromMinutes(5));
        _sender.OnSend = (_, token) => Task.Delay(Timeout.Infinite, token);
        _queue.TryEnqueue(Message("stuck"));

        await worker.StartAsync(CancellationToken.None);
        await _sender.FirstCall.WaitAsync(Patience);
        await worker.StopAsync(new CancellationToken(canceled: true)).WaitAsync(Patience);
        await worker.ExecuteTask!.WaitAsync(Patience);

        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task Stop_WithAnEmptyQueue_EndsWithoutAWarning()
    {
        using var worker = CreateWorker();
        await worker.StartAsync(CancellationToken.None);

        await worker.StopAsync(CancellationToken.None).WaitAsync(Patience);

        Assert.Empty(_logger.Messages);
    }

    [Fact]
    public async Task ATemporaryFailure_IsRetried()
    {
        using var worker = CreateWorker();
        _sender.OnSend = (_, _) => _sender.Calls < EmailWorker.MaxAttempts
            ? throw new InvalidOperationException("try later")
            : Task.CompletedTask;
        _queue.TryEnqueue(Message("retry me"));

        await worker.StartAsync(CancellationToken.None);
        await worker.StopAsync(CancellationToken.None).WaitAsync(Patience);

        Assert.Equal(new[] { "retry me" }, _sender.Sent);
    }

    [Fact]
    public async Task APermanentFailure_IsDropped_AndTheNextEmailIsStillSent()
    {
        using var worker = CreateWorker();
        _sender.OnSend = (message, _) => message.Subject == "bad"
            ? throw new InvalidOperationException("rejected")
            : Task.CompletedTask;
        _queue.TryEnqueue(Message("bad"));
        _queue.TryEnqueue(Message("good"));

        await worker.StartAsync(CancellationToken.None);
        await worker.StopAsync(CancellationToken.None).WaitAsync(Patience);

        Assert.Equal(EmailWorker.MaxAttempts + 1, _sender.Calls);
        Assert.Equal(new[] { "good" }, _sender.Sent);
        Assert.DoesNotContain(_logger.Messages, m => m.Contains("user@example.com"));
    }

    [Fact]
    public void Queue_RefusesEmails_WhenFull()
    {
        for (var i = 0; i < EmailQueue.Capacity; i++)
            Assert.True(_queue.TryEnqueue(Message("ok")));

        Assert.False(_queue.TryEnqueue(Message("one too many")));
        Assert.Equal(EmailQueue.Capacity, _queue.Count);
    }

    [Fact]
    public async Task NullSender_DoesNothing()
    {
        await new NullEmailSender(NullLogger<NullEmailSender>.Instance)
            .SendAsync(Message("ignored"), CancellationToken.None);
    }

    private sealed class StubSender : IEmailSender
    {
        private readonly TaskCompletionSource _firstCall =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        public Func<EmailMessage, CancellationToken, Task> OnSend { get; set; } =
            (_, _) => Task.CompletedTask;
        public ConcurrentQueue<string> Sent { get; } = new();
        public int Calls => _calls;
        public Task FirstCall => _firstCall.Task;

        public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            _firstCall.TrySetResult();
            await OnSend(message, cancellationToken);
            Sent.Enqueue(message.Subject);
        }
    }

    private sealed class ListLogger : ILogger<EmailWorker>
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Enqueue(formatter(state, exception));
    }
}
