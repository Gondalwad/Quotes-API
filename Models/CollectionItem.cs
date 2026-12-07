
// addedd as part of AggregateRoot pattern
public record CollectionItem
{
    public int QuoteId { get; }

    public DateTime AddedAt { get; }

    public CollectionItem(int quoteId, DateTime addedAt)
    {
        QuoteId = quoteId;
        AddedAt = addedAt;
    }
}