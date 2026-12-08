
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

            _name = value;
        }
    }
    public string OwnerId { get; set; }

    private readonly List<CollectionItem> _items = new();

    public IReadOnlyList<CollectionItem> Items =>
        _items.AsReadOnly();

    // constructor for EF Core
    public Collection(string name, string ownerId)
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

        Name = name;
        OwnerId = ownerId;
    }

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