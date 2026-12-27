namespace QuotesApi.Validators;

/// <summary>
/// Checks quote input. Each method returns the errors by field name; an
/// empty dictionary means the input is valid.
/// </summary>
public static class QuoteValidator
{
    // Body of POST /api/quotes. Lengths are checked after trimming, because
    // Quote.Create stores the trimmed values.
    public static Dictionary<string, string[]> Validate(
        string? author, string? text)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(author))
            errors["author"] = ["Author is required."];
        else if (AuthorError(author.Trim()) is { } authorError)
            errors["author"] = [authorError];

        if (string.IsNullOrWhiteSpace(text))
            errors["text"] = ["Quote text is required."];
        else if (text.Trim().Length > InputRules.MaxTextLength)
            errors["text"] = [$"Quote text must be at most {InputRules.MaxTextLength} characters."];
        else if (InputRules.HasControlCharacters(text, allowLineBreaks: true))
            errors["text"] = ["Quote text contains characters that are not allowed."];

        return errors;
    }

    // Filters of GET /api/quotes. Both are optional: null or blank means
    // "no filter". Search also covers quote text, so it allows symbols.
    public static Dictionary<string, string[]> ValidateFilters(
        string? search, string? author)
    {
        var errors = new Dictionary<string, string[]>();

        if (!string.IsNullOrWhiteSpace(author) &&
            AuthorError(author.Trim()) is { } authorError)
        {
            errors["author"] = [authorError];
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();

            if (term.Length > InputRules.MaxSearchLength)
                errors["search"] = [$"Search must be at most {InputRules.MaxSearchLength} characters."];
            else if (InputRules.HasControlCharacters(term))
                errors["search"] = ["Search contains characters that are not allowed."];
        }

        return errors;
    }

    // One rule for creating and filtering, so every author that can be saved
    // can also be found. Returns null when the author is valid.
    private static string? AuthorError(string author)
    {
        if (author.Length > InputRules.MaxAuthorLength)
            return $"Author must be at most {InputRules.MaxAuthorLength} characters.";

        return InputRules.HasOnlyNameCharacters(author)
            ? null
            : $"Author {InputRules.NameCharactersMessage}.";
    }
}