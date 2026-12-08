
namespace QuotesApi.Models;

public class Quote
{
    public const int MaxAuthorLength = 200;
    public const int MaxTextLength = 1000;

    public int Id { get; private set; }

    public string Author { get; private set; } = string.Empty;

    // Private setter and no method changes it => Text is fixed after creation.
    public string Text { get; private set; } = string.Empty;

    public bool IsDeleted { get; private set; }

    // Used by EF Core when loading quotes from the database.
    private Quote() { }

    private Quote(string author, string text)
    {
        Author = author;
        Text = text;
    }

    // The only way to create a Quote: returns either a valid quote or the errors.
    public static (Quote? Quote, List<DomainError> Errors) Create(string? author, string? text)
    {
        var errors = new List<DomainError>();

        if (string.IsNullOrWhiteSpace(author))
            errors.Add(new DomainError("author", "Author is required."));
        else if (author.Trim().Length > MaxAuthorLength)
            errors.Add(new DomainError("author", $"Author must be at most {MaxAuthorLength} characters."));

        if (string.IsNullOrWhiteSpace(text))
            errors.Add(new DomainError("text", "Quote text is required."));
        else if (text.Trim().Length > MaxTextLength)
            errors.Add(new DomainError("text", $"Quote text must be at most {MaxTextLength} characters."));

        if (errors.Count > 0)
            return (null, errors);

        return (new Quote(author!.Trim(), text!.Trim()), errors);
    }

    public void SoftDelete()
    {
        IsDeleted = true;
    }
}
