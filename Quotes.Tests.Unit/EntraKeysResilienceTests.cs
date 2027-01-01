using System.Net;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;
using Polly.RateLimiting;
using Polly.Timeout;
using QuotesApi.Extensions;
using Xunit.Abstractions;

namespace Quotes.Tests.Unit;

// The app's real pipeline; only the network behind it is replaced.
public class EntraKeysResilienceTests(ITestOutputHelper output)
{
    private const string Url = "https://login.example.com/keys";
    private static readonly TimeSpan Break = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task Circuit_OpensUnderSustainedFailure_ThenRecovers()
    {
        var server = new FakeServer { Status = HttpStatusCode.ServiceUnavailable };
        var logs = new CircuitLog(output);
        using var services = CreateServices(server, logs);
        var client = CreateClient(services);

        // Sustained failure: one call and its two retries.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync(Url)).StatusCode);
        Assert.Equal(3, server.Calls);

        // Open: calls fail at once and do not reach the server.
        for (var i = 0; i < 5; i++)
            await Assert.ThrowsAsync<BrokenCircuitException>(() => client.GetAsync(Url));
        Assert.Equal(3, server.Calls);

        // Recovery: after the break one trial call succeeds and closes it.
        server.Status = HttpStatusCode.OK;
        await Task.Delay(Break * 1.3);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Url)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Url)).StatusCode);

        Assert.Equal(5, server.Calls);
        Assert.Collection(logs.Messages,
            m => Assert.Contains("circuit OPEN", m),
            m => Assert.Contains("circuit HALF-OPEN", m),
            m => Assert.Contains("circuit CLOSED", m));
    }

    [Fact]
    public async Task Circuit_OpensAgain_WhenTheTrialCallFails()
    {
        var server = new FakeServer { Status = HttpStatusCode.ServiceUnavailable };
        using var services = CreateServices(server);
        var client = CreateClient(services);
        await client.GetAsync(Url);

        await Task.Delay(Break * 1.3);

        // The trial call fails, so its own retry already meets an open circuit.
        await Assert.ThrowsAsync<BrokenCircuitException>(() => client.GetAsync(Url));
        Assert.Equal(4, server.Calls);
    }

    [Fact]
    public async Task Get_IsRetried_UntilItSucceeds()
    {
        var server = new FakeServer { FailFirst = 1 };
        using var services = CreateServices(server);

        var response = await CreateClient(services).GetAsync(Url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, server.Calls);
    }

    [Fact]
    public async Task Post_IsNotRetried()
    {
        var server = new FakeServer { Status = HttpStatusCode.ServiceUnavailable };
        using var services = CreateServices(server);

        var response = await CreateClient(services).PostAsync(Url, null);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, server.Calls);
    }

    [Fact]
    public async Task HangingCall_IsCutOffPerAttempt()
    {
        var server = new FakeServer { Release = new TaskCompletionSource() };
        using var services = CreateServices(server, settings: ("AttemptTimeout", "00:00:00.100"));

        await Assert.ThrowsAsync<TimeoutRejectedException>(
            () => CreateClient(services).GetAsync(Url));

        Assert.Equal(3, server.Calls);
    }

    [Fact]
    public async Task HangingCall_IsCutOffInTotal()
    {
        var server = new FakeServer { Release = new TaskCompletionSource() };
        using var services = CreateServices(server, settings: ("TotalTimeout", "00:00:00.200"));

        await Assert.ThrowsAsync<TimeoutRejectedException>(
            () => CreateClient(services).GetAsync(Url));

        Assert.Equal(1, server.Calls);
    }

    [Fact]
    public async Task Bulkhead_LimitsSimultaneousCalls_AndRejectsTheRest()
    {
        var server = new FakeServer { Release = new TaskCompletionSource() };
        using var services = CreateServices(server);
        var client = CreateClient(services);

        var accepted = Enumerable
            .Range(0, HttpResilienceExtensions.MaxConcurrentCalls + HttpResilienceExtensions.MaxQueuedCalls)
            .Select(_ => client.GetAsync(Url)).ToArray();

        await Assert.ThrowsAsync<RateLimiterRejectedException>(() => client.GetAsync(Url));
        Assert.Equal(HttpResilienceExtensions.MaxConcurrentCalls, server.Calls);

        server.Release.SetResult();
        Assert.All(await Task.WhenAll(accepted),
            r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
    }

    [Theory]
    [InlineData(AuthSchemes.Entra)]
    [InlineData(AuthSchemes.Gateway)]
    public async Task SignIn_DownloadsItsKeysThroughThePipeline(string scheme)
    {
        var server = new FakeServer { Status = HttpStatusCode.ServiceUnavailable };
        using var services = CreateServices(server);
        var options = services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(scheme);

        await Assert.ThrowsAnyAsync<Exception>(
            () => options.ConfigurationManager!.GetConfigurationAsync(CancellationToken.None));

        // Three calls: only the pipeline retries.
        Assert.Equal(3, server.Calls);
    }

    private static HttpClient CreateClient(IServiceProvider services) =>
        services.GetRequiredService<IHttpClientFactory>()
            .CreateClient(HttpResilienceExtensions.EntraKeysClient);

    private static ServiceProvider CreateServices(
        FakeServer server, CircuitLog? logs = null, params (string Key, string Value)[] settings)
    {
        // Short waits, and limits that only the timeout tests can reach.
        var values = new Dictionary<string, string?>
        {
            ["Resilience:EntraKeys:RetryDelay"] = "00:00:00.010",
            ["Resilience:EntraKeys:AttemptTimeout"] = "00:00:20",
            ["Resilience:EntraKeys:TotalTimeout"] = "00:00:30",
            ["Resilience:EntraKeys:BreakDuration"] = Break.ToString(),
            ["Entra:TenantId"] = Guid.Empty.ToString(),
            ["Entra:ClientId"] = Guid.Empty.ToString()
        };
        foreach (var (key, value) in settings)
            values[$"Resilience:EntraKeys:{key}"] = value;

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration)
            .AddLogging(logging => { if (logs is not null) logging.AddProvider(logs); })
            .AddInfrastructure(configuration)
            .AddHttpResilience();
        services.AddHttpClient(HttpResilienceExtensions.EntraKeysClient)
            .ConfigurePrimaryHttpMessageHandler(() => server);

        return services.BuildServiceProvider();
    }

    private sealed class FakeServer : HttpMessageHandler
    {
        private int _calls;

        public int Calls => _calls;
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public int FailFirst { get; init; }

        /// <summary>When set, no call is answered until it completes.</summary>
        public TaskCompletionSource? Release { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var call = Interlocked.Increment(ref _calls);
            if (Release is not null)
                await Release.Task.WaitAsync(cancellationToken);

            return new HttpResponseMessage(
                call <= FailFirst ? HttpStatusCode.ServiceUnavailable : Status);
        }
    }

    // Keeps the circuit's own log lines and shows them in the test output.
    private sealed class CircuitLog(ITestOutputHelper output) : ILoggerProvider, ILogger
    {
        public List<string> Messages { get; } = [];

        public ILogger CreateLogger(string categoryName) =>
            categoryName == "QuotesApi.EntraKeysCircuit"
                ? this
                : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Dispose() { }

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var message = formatter(state, exception);
            Messages.Add(message);
            output.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {message}");
        }
    }
}
