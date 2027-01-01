using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Polly.CircuitBreaker;
using QuotesApi.Middleware;

public class ExceptionMiddlewareTests
{
    private readonly RecordingLogger _logger = new();

    private ExceptionMiddleware CreateMiddleware(RequestDelegate next) =>
        new(next, _logger);

    private static DefaultHttpContext CreateContext()
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/quotes";
        context.Response.Body = new MemoryStream();
        return context;
    }

    [Fact]
    public async Task UnhandledException_Returns500ProblemDetails()
    {
        var context = CreateContext();
        var middleware = CreateMiddleware(
            _ => throw new InvalidOperationException("db is down"));

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        context.Response.ContentType.Should().StartWith("application/problem+json");

        context.Response.Body.Position = 0;
        var problem = await JsonSerializer.DeserializeAsync<JsonElement>(
            context.Response.Body);

        problem.GetProperty("status").GetInt32().Should().Be(500);
        problem.GetProperty("title").GetString().Should().Be("Internal Server Error");
        problem.GetProperty("instance").GetString().Should().Be("/api/quotes");
        // Exception details must not leak to the client.
        problem.GetRawText().Should().NotContain("db is down");

        _logger.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Error && e.Exception is InvalidOperationException);
    }

    public static TheoryData<Exception> DependencyFailures => new()
    {
        new RetryLimitExceededException("database"),
        new BrokenCircuitException("circuit")
    };

    [Theory]
    [MemberData(nameof(DependencyFailures))]
    public async Task UnavailableDependency_Returns503_WithRetryAfter(Exception failure)
    {
        var context = CreateContext();

        await CreateMiddleware(_ => throw failure).InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        context.Response.Headers.RetryAfter.ToString().Should().Be("10");
    }

    [Fact]
    public async Task ClientAbortedRequest_IsLoggedAndNot500()
    {
        using var aborted = new CancellationTokenSource();
        aborted.Cancel();
        var context = CreateContext();
        context.RequestAborted = aborted.Token;
        var middleware = CreateMiddleware(
            _ => throw new OperationCanceledException(aborted.Token));

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        context.Response.Body.Length.Should().Be(0);
        _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Information);
    }

    [Fact]
    public async Task CancellationNotCausedByClient_IsTreatedAsServerError()
    {
        // e.g. an internal timeout: the request itself was not aborted.
        var context = CreateContext();
        var middleware = CreateMiddleware(
            _ => throw new OperationCanceledException());

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task ExceptionAfterResponseStarted_IsRethrown()
    {
        var context = CreateContext();
        context.Features.Set<IHttpResponseFeature>(new StartedResponseFeature());
        var middleware = CreateMiddleware(
            _ => throw new InvalidOperationException("mid-stream"));

        var act = () => middleware.InvokeAsync(context);

        // Headers are already sent, so a 500 can't be written; rethrow so
        // the server aborts the connection.
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("mid-stream");
        _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error);
    }

    private sealed class StartedResponseFeature : HttpResponseFeature
    {
        public override bool HasStarted => true;
    }

    private sealed class RecordingLogger : ILogger<ExceptionMiddleware>
    {
        public List<(LogLevel Level, Exception? Exception)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, exception));
    }
}
