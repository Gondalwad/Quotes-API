using System.Security.Claims;

namespace QuotesApi.Features.Collections;

/// <summary>
/// The authenticated user a collection belongs to: the validated "sub"
/// and "iss" claims together. A subject alone is not unique, because two
/// issuers (internal JWT and Entra) can issue the same subject value.
/// </summary>
public sealed record CollectionOwner
{
    // Size of the indexed Collections.OwnerId and OwnerIssuer columns.
    public const int MaxIdentifierLength = 255;

    public string Subject { get; }

    public string Issuer { get; }

    public CollectionOwner(string subject, string issuer)
    {
        if (!IsUsableIdentifier(subject))
        {
            throw new ArgumentException(
                "Subject must be 1 to 255 characters without leading or trailing whitespace.",
                nameof(subject));
        }

        if (!IsUsableIdentifier(issuer))
        {
            throw new ArgumentException(
                "Issuer must be 1 to 255 characters without leading or trailing whitespace.",
                nameof(issuer));
        }

        Subject = subject;
        Issuer = issuer;
    }

    /// <summary>
    /// Reads the owner from a principal that the authentication schemes
    /// have already validated. Returns null when either claim is missing
    /// or unusable; the caller must then refuse the request.
    /// </summary>
    public static CollectionOwner? FromPrincipal(ClaimsPrincipal user)
    {
        var subject = user.FindFirst("sub")?.Value;
        var issuer = user.FindFirst("iss")?.Value;

        return IsUsableIdentifier(subject) && IsUsableIdentifier(issuer)
            ? new CollectionOwner(subject!, issuer!)
            : null;
    }

    // SQL Server's "=" ignores trailing spaces even under a binary
    // collation, so "abc" and "abc " would compare equal in a query.
    // Rejecting identifiers with surrounding whitespace keeps such values
    // out of the database and out of every owner filter.
    private static bool IsUsableIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= MaxIdentifierLength &&
        value.Trim().Length == value.Length;
}
