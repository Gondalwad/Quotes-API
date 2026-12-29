namespace QuotesApi.Models;

/// <summary>
/// Remembers that a consumer handled a message. The key is both columns,
/// because every subscription gets its own copy with the same MessageId.
/// </summary>
public class ProcessedMessage
{
    public const int MaxMessageIdLength = 128; // the Service Bus limit

    public string MessageId { get; set; } = string.Empty;

    public string Consumer { get; set; } = string.Empty;

    public DateTimeOffset ProcessedAt { get; set; }
}
