using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using QuotesApi.Options;

namespace QuotesApi.Extensions;

public static class HttpResilienceExtensions
{
    public const string EntraKeysClient = "entra-keys";

    public const int MaxConcurrentCalls = 4;
    public const int MaxQueuedCalls = 10;

    /// <summary>
    /// The HTTP client that downloads Microsoft's token signing keys. The
    /// strategies run from the outside in, in the order they are added.
    /// </summary>
    public static IServiceCollection AddHttpResilience(
        this IServiceCollection services)
    {
        services.AddOptions<EntraKeysResilienceOptions>()
            .BindConfiguration(EntraKeysResilienceOptions.SectionName);

        // The sign-in schemes keep this client for the app's lifetime, so the
        // handler stays too. Renewing its connections picks up DNS changes.
        services.AddHttpClient(EntraKeysClient, client =>
            {
                client.Timeout = Timeout.InfiniteTimeSpan; // the pipeline has its own
                client.MaxResponseContentBufferSize = 10 * 1024 * 1024;
            })
            .UseSocketsHttpHandler((handler, _) =>
                handler.PooledConnectionLifetime = TimeSpan.FromMinutes(5))
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan)
            .AddResilienceHandler("entra", (builder, context) =>
            {
                var options = context.ServiceProvider
                    .GetRequiredService<IOptions<EntraKeysResilienceOptions>>().Value;
                var logger = context.ServiceProvider
                    .GetRequiredService<ILoggerFactory>()
                    .CreateLogger("QuotesApi.EntraKeysCircuit");

                // Bulkhead: a slow Entra can hold only this many calls.
                builder.AddConcurrencyLimiter(MaxConcurrentCalls, MaxQueuedCalls);

                builder.AddTimeout(options.TotalTimeout);

                var retry = new HttpRetryStrategyOptions
                {
                    MaxRetryAttempts = 2,
                    Delay = options.RetryDelay,
                    BackoffType = DelayBackoffType.Exponential,
                    UseJitter = true
                };
                // Repeating a POST could do its work twice.
                retry.DisableForUnsafeHttpMethods();
                builder.AddRetry(retry);

                // Inside the retry, so every attempt counts. The minimum is
                // low because keys are downloaded rarely.
                builder.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
                {
                    FailureRatio = 0.5,
                    MinimumThroughput = 3,
                    SamplingDuration = TimeSpan.FromSeconds(30),
                    BreakDuration = options.BreakDuration,
                    OnOpened = args =>
                    {
                        logger.LogWarning(
                            "Entra keys circuit OPEN for {BreakSeconds} s",
                            args.BreakDuration.TotalSeconds);
                        return default;
                    },
                    OnHalfOpened = _ =>
                    {
                        logger.LogInformation("Entra keys circuit HALF-OPEN, trying one call");
                        return default;
                    },
                    OnClosed = _ =>
                    {
                        logger.LogInformation("Entra keys circuit CLOSED");
                        return default;
                    }
                });

                builder.AddTimeout(options.AttemptTimeout);
            });

        return services;
    }
}
