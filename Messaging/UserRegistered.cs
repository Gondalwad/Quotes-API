using System.Text.Json;
using Azure.Messaging.ServiceBus;

namespace QuotesApi.Messaging;

/// <summary>Published to the user-registered topic after an account is saved.</summary>
public sealed record UserRegistered(int UserId, string Email, DateTimeOffset RegisteredAt)
{
    /// <summary>
    /// The idempotency key. It comes from the user, not from a random value,
    /// so publishing the same registration twice gives the same key.
    /// </summary>
    public string MessageId => $"user-registered-{UserId}";

    public ServiceBusMessage ToMessage() =>
        new(BinaryData.FromObjectAsJson(new { UserId, Email, RegisteredAt }))
        {
            MessageId = MessageId,
            Subject = nameof(UserRegistered),
            ContentType = "application/json"
        };

    /// <summary>Returns null if the body is not a usable event.</summary>
    public static UserRegistered? TryParse(BinaryData body)
    {
        try
        {
            var parsed = body.ToObjectFromJson<UserRegistered>();
            return parsed is { UserId: > 0 } && !string.IsNullOrWhiteSpace(parsed.Email)
                ? parsed
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
