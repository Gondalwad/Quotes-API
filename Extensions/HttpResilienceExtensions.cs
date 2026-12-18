
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Serilog;
namespace QuotesApi.Extensions;

public static class HttpResilienceExtensions
{
    public static IServiceCollection AddHttpResilience(
        this IServiceCollection services)
    {
        services.AddHttpClient("external-api")
            .AddResilienceHandler("default", builder =>
            {
                // Maximum time allowed for the complete request pipeline.
                builder.AddTimeout(TimeSpan.FromSeconds(10));

                // Retry failed requests 3 times using exponential backoff and jitter.
                builder.AddRetry(new HttpRetryStrategyOptions
                {
                    MaxRetryAttempts = 3,
                    Delay = TimeSpan.FromMilliseconds(500),
                    BackoffType = DelayBackoffType.Exponential,
                    UseJitter = true,

                    OnRetry = args =>
                    {
                        Log.Warning(
                            "HTTP retry {Attempt} after {DelayMs} ms. Status: {StatusCode}. Error: {Error}",
                            args.AttemptNumber + 1,
                            args.RetryDelay.TotalMilliseconds,
                            args.Outcome.Result?.StatusCode,
                            args.Outcome.Exception?.Message);

                        return default;
                    }
                });

                // Open circuit when 50% of at least 10 requests fail within 30 seconds.
                builder.AddCircuitBreaker(
                    new HttpCircuitBreakerStrategyOptions
                    {
                        FailureRatio = 0.5,
                        SamplingDuration = TimeSpan.FromSeconds(30),
                        MinimumThroughput = 10,
                        BreakDuration = TimeSpan.FromSeconds(30)
                    });
            });

        return services;
    }
}
