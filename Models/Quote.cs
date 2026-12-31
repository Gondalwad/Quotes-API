
namespace QuotesApi.Models;

public class Quote
{
    public int Id { get; set; }

    public string Author { get; set; } = string.Empty;

    public string Text { get; set; } = string.Empty;

    public string? OwnerId { get; set; }

    public string? OwnerIssuer { get; set; }

    // Soft delete: the row stays in the database, but no API returns it.
    public bool IsDeleted { get; set; }

    private DateTime _createdAt;

    // Set by the database (DEFAULT SYSUTCDATETIME()) when the row is
    // inserted; the API never writes it. The column is datetime2 holding
    // UTC, so the value is marked as UTC here: EF Core and Dapper both
    // assign through this setter, and JSON then ends in "Z".
    public DateTime CreatedAt
    {
        get => _createdAt;
        set => _createdAt = DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }

    public static Quote Create(
    string? author,
    string? text,
    string? ownerId,
    string? ownerIssuer)
    {
        if (string.IsNullOrWhiteSpace(author))
            throw new ArgumentException(
                "Author is required.", nameof(author));

        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException(
                "Quote text is required.", nameof(text));

        if (string.IsNullOrWhiteSpace(ownerId))
            throw new ArgumentException(
                "Owner ID is required.", nameof(ownerId));

        if (string.IsNullOrWhiteSpace(ownerIssuer))
            throw new ArgumentException(
                "Owner issuer is required.", nameof(ownerIssuer));

        return new Quote
        {
            Author = author.Trim(),
            Text = text.Trim(),
            OwnerId = ownerId,
            OwnerIssuer = ownerIssuer
        };
    }
}
