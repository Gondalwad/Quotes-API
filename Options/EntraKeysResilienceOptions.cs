namespace QuotesApi.Options;

/// <summary>Typed view of the "Resilience:EntraKeys" configuration section.</summary>
public record EntraKeysResilienceOptions
{
    public const string SectionName = "Resilience:EntraKeys";

    /// <summary>Wait before the first retry; the next wait is longer.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(200);

    public TimeSpan AttemptTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>For all attempts and the waits between them.</summary>
    public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromSeconds(7);

    /// <summary>How long the open circuit blocks calls before it tries one.</summary>
    public TimeSpan BreakDuration { get; init; } = TimeSpan.FromSeconds(15);
}
