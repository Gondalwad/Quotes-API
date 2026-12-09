namespace QuotesApi.Validators;

public static class QuoteValidator
{
    public static Dictionary<string, string[]> Validate(
        string? author, string? text)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(author))
            errors["author"] = ["Author is required."];

        if (string.IsNullOrWhiteSpace(text))
            errors["text"] = ["Quote text is required."];

        return errors;
    }
}