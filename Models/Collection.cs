using QuotesApi.Validators;

// addedd as part of AggregateRoot pattern
public class Collection
{
    public int Id { get; set; }

    private string _name = string.Empty;

    public string Name
    {
        get => _name;
        set
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length < 3 || value.Length > 80)
            {
                throw new ArgumentException("Name must be between 3 and 80 characters.");
            }

            // EF Core loads rows through the field, so names saved before
            // this rule existed can still be read.
            if (!InputRules.HasOnlyNameCharacters(value))
            {
                throw new ArgumentException(
                    $"Name {InputRules.NameCharactersMessage}.");
            }

            _name = value;
        }
    }

    // Ownership is set once, from the authenticated user's validated
    // "sub" and "iss" claims, and can't be changed afterwards.
    public string OwnerId { get; private set; } = string.Empty;

    // Null only for legacy collections created before the issuer was
    // stored. Their owner can't be established, so IsOwnedBy is always
    // false for them.
    public string? OwnerIssuer { get; private set; }

    private readonly List<CollectionItem> _items = new();

    public IReadOnlyList<CollectionItem> Items =>
        _items.AsReadOnly();

    // constructor for EF Core: it sets the mapped properties itself, so
    // legacy rows (no issuer) can still be loaded and then rejected by
    // IsOwnedBy instead of failing the owner validation below.
    private Collection()
    {
    }

    public Collection(string name, string ownerId, string ownerIssuer)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Name cannot be empty.");
        }

        name = name.Trim();

        if (name.Length < 3 || name.Length > 80)
        {
            throw new ArgumentException(
                "Name must be between 3 and 80 characters.");
        }

        if (string.IsNullOrWhiteSpace(ownerId))
        {
            throw new ArgumentException(
                "Owner ID is required.", nameof(ownerId));
        }

        if (string.IsNullOrWhiteSpace(ownerIssuer))
        {
            throw new ArgumentException(
                "Owner issuer is required.", nameof(ownerIssuer));
        }

        Name = name;
        OwnerId = ownerId;
        OwnerIssuer = ownerIssuer;
    }

    // Exact (ordinal, case-sensitive) match on both subject and issuer:
    // the same "sub" from a different issuer is a different user.
    public bool IsOwnedBy(string ownerId, string ownerIssuer) =>
        OwnerIssuer is not null &&
        string.Equals(OwnerId, ownerId, StringComparison.Ordinal) &&
        string.Equals(OwnerIssuer, ownerIssuer, StringComparison.Ordinal);

    //
    public void AddItem(int quoteId, IClock clock)
    {
        if (_items.Count >= 50)
        {
            throw new InvalidOperationException(
                "Collection cannot contain more than 50 items.");
        }

        if (_items.Any(item => item.QuoteId == quoteId))
        {
            throw new InvalidOperationException(
                "Quote already exists in the collection.");
        }

        // used that singleton IClock to get the current UTC time instead of DateTime.UtcNow
        var item = new CollectionItem(
            quoteId, clock.UtcNow.UtcDateTime);

        _items.Add(item);
    }

    public void RemoveItem(int quoteId)
    {
        var item = _items.FirstOrDefault(
            item => item.QuoteId == quoteId);

        if (item == null)
        {
            throw new InvalidOperationException(
                "Quote does not exist in the collection.");
        }

        _items.Remove(item);
    }
}