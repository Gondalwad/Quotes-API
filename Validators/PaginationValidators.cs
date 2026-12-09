namespace QuotesApi.Validators;

public static class PaginationValidator
{
    public static Dictionary<string, string[]> Validate(
        int page, int size)
    {
        var errors = new Dictionary<string, string[]>();

        if (page < 1)
            errors["page"] = ["Page must be at least 1."];

        if (size < 1 || size > 100)
            errors["size"] = ["Size must be between 1 and 100."];

        if (page >= 1 && size >= 1 &&
            (long)(page - 1) * size > int.MaxValue)
        {
            errors["page"] = ["Page offset is too large."];
        }

        return errors;
    }
}