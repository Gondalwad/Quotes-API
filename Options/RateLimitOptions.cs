namespace QuotesApi.Options;

/// <summary>
/// Typed view of the "RateLimiting" configuration section. Each limit
/// applies per client IP address and per endpoint.
/// </summary>
public record RateLimitOptions
{
    public const string SectionName = "RateLimiting";

    public RateLimitRule Login { get; init; } = new();

    public RateLimitRule Register { get; init; } = new();

    public RateLimitRule Refresh { get; init; } = new();
}

/// <summary>At most PermitLimit requests in each Window.</summary>
public record RateLimitRule
{
    public int PermitLimit { get; init; }

    public TimeSpan Window { get; init; }

    public bool IsValid => PermitLimit > 0 && Window > TimeSpan.Zero;
}
