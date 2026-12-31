namespace QuotesApi.Models;

/// <summary>
/// An event waiting to be published. It is saved in the same transaction as
/// the user, so either both exist or neither does.
/// </summary>
public class OutboxMessage
{
    public long Id { get; set; }

    /// <summary>The UserRegistered event as JSON.</summary>
    public string Payload { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Null until the event is published.</summary>
    public DateTimeOffset? SentAt { get; set; }
}
