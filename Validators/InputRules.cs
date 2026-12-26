using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace QuotesApi.Validators;

/// <summary>
/// Shared rules for text that clients send. SQL injection is prevented by
/// parameterized queries; these rules keep bad data out and limit its size.
/// </summary>
public static partial class InputRules
{
    // Matches the Quotes.Author column, nvarchar(100). A longer value would
    // fail in the database with a 500 instead of a clear 400.
    public const int MaxAuthorLength = 100;

    // Quotes.Text is nvarchar(max), so the API has to set the limit.
    public const int MaxTextLength = 1000;

    public const int MaxSearchLength = 100;

    // The practical maximum length of an email address.
    public const int MaxEmailLength = 254;

    public const int MinPasswordLength = 8;

    // BCrypt ignores everything after the first 72 bytes, so two longer
    // passwords that start the same would unlock the same account. This is
    // bytes, not characters: "é" takes 2 bytes and an emoji takes 4.
    public const int MaxPasswordBytes = 72;

    // End of an error message; callers put the field name in front of it.
    public const string NameCharactersMessage =
        "can only contain letters, digits, spaces and . , ' ’ - & ( )";

    // Punctuation found in real names, e.g. "O'Brien" or "King, Jr.".
    private const string NamePunctuation = " .,'’-&()";

    /// <summary>
    /// Letters and digits of any language, spaces and common name
    /// punctuation. Used for authors and collection names.
    /// </summary>
    public static bool HasOnlyNameCharacters(string value)
    {
        // Runes, not chars: some letters are stored as two chars.
        foreach (var rune in value.EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune) || IsMarkOrJoiner(rune))
                continue;

            if (!rune.IsBmp || !NamePunctuation.Contains((char)rune.Value))
                return false;
        }

        return true;
    }

    /// <summary>
    /// True if the value has invisible control characters such as NUL or
    /// ESC. Line breaks and tabs can be allowed for multi-line text.
    /// </summary>
    public static bool HasControlCharacters(
        string value, bool allowLineBreaks = false) =>
        value.Any(c => char.IsControl(c) &&
                       !(allowLineBreaks && c is ('\r' or '\n' or '\t')));

    /// <summary>Checks the length, format and characters of an email.</summary>
    public static bool IsValidEmail(string email) =>
        // The length check first keeps the regex off very long input.
        email.Length <= MaxEmailLength && EmailRegex().IsMatch(email);

    // Combining marks (accents, Indic vowel signs) and the zero-width
    // joiners that some scripts need to write names correctly.
    private static bool IsMarkOrJoiner(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is
            UnicodeCategory.NonSpacingMark or
            UnicodeCategory.SpacingCombiningMark ||
        rune.Value is 0x200C or 0x200D;

    // Three parts: name (dots only between other characters), "@", then a
    // domain with at least one dot. \z, not $: "$" would also accept a trailing newline.
    [GeneratedRegex(
        @"^[A-Za-z0-9_%+'-]+(\.[A-Za-z0-9_%+'-]+)*" +
        @"@([A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?\.)+" +
        @"([A-Za-z]{2,}|xn--[A-Za-z0-9-]*[A-Za-z0-9])\z")]
    private static partial Regex EmailRegex();
}
