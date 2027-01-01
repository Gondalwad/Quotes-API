namespace QuotesApi.Messaging;

/// <summary>Typed view of the "ServiceBus" configuration section.</summary>
public record ServiceBusOptions
{
    public const string SectionName = "ServiceBus";

    /// <summary>
    /// Azure, e.g. my-namespace.servicebus.windows.net. The app signs in with
    /// its managed identity, so there is no secret.
    /// </summary>
    public string FullyQualifiedNamespace { get; init; } = string.Empty;

    /// <summary>Local emulator only: it does not support managed identity.</summary>
    public string ConnectionString { get; init; } = string.Empty;

    public string TopicName { get; init; } = "user-registered";
    public string EmailSubscription { get; init; } = "email-notification";
    public string AuditSubscription { get; init; } = "audit-events";

    /// <summary>Competing consumers per subscription, in each app instance.</summary>
    public int ConsumersPerSubscription { get; init; } = 2;

    /// <summary>Wait before the 2nd attempt; each later wait is three times longer.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long each worker may finish its current messages at shutdown. The
    /// two workers stop one after the other, within the host's 30 seconds.
    /// </summary>
    public TimeSpan ShutdownTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public bool IsEnabled =>
        FullyQualifiedNamespace.Length > 0 || ConnectionString.Length > 0;

    public bool HasOneConnection =>
        FullyQualifiedNamespace.Length == 0 || ConnectionString.Length == 0;

    public bool HasValidNamespace =>
        FullyQualifiedNamespace.Length == 0 ||
        (FullyQualifiedNamespace.Contains('.') &&
         Uri.CheckHostName(FullyQualifiedNamespace) == UriHostNameType.Dns);

    public bool HasValidLimits =>
        ConsumersPerSubscription is >= 1 and <= 20 &&
        RetryDelay >= TimeSpan.Zero && RetryDelay <= TimeSpan.FromSeconds(30) &&
        ShutdownTimeout >= TimeSpan.Zero && ShutdownTimeout <= TimeSpan.FromSeconds(12);
}
