using FluentAssertions;
using QuotesApi.Validators;

// Limits and allowed characters for client input (InputRules and the
// validators that use it).
public class InputRulesTests
{
    [Theory]
    [InlineData("O'Brien")]
    [InlineData("O’Brien")]
    [InlineData("José Ortega y Gasset")]
    [InlineData("Jose\u0301")]          // accent as a separate combining mark
    [InlineData("50 Cent")]
    [InlineData("Martin Luther King, Jr.")]
    [InlineData("Jean-Luc (attributed) & Co.")]
    [InlineData("रवीन्द्रनाथ")]
    [InlineData("孔子")]
    public void HasOnlyNameCharacters_AcceptsRealNames(string value) =>
        InputRules.HasOnlyNameCharacters(value).Should().BeTrue();

    [Theory]
    [InlineData("<script>")]
    [InlineData("%")]
    [InlineData("a;b")]
    [InlineData("a{b}")]
    [InlineData("a_b")]
    [InlineData("a\"b")]
    [InlineData("a\nb")]
    [InlineData("a\0b")]
    [InlineData("a😀")]
    public void HasOnlyNameCharacters_RejectsOtherCharacters(string value) =>
        InputRules.HasOnlyNameCharacters(value).Should().BeFalse();

    [Theory]
    [InlineData("user@example.com", true)]
    [InlineData("first.last+tag@mail.example.co.in", true)]
    [InlineData("o'brien@example.com", true)]
    [InlineData("user@example.com\n", false)]
    [InlineData("<b>@example.com", false)]
    [InlineData("a..b@example.com", false)]
    [InlineData(".a@example.com", false)]
    [InlineData("user@-example.com", false)]
    [InlineData("user@example..com", false)]
    public void IsValidEmail_ChecksCharacters(string email, bool expected) =>
        InputRules.IsValidEmail(email).Should().Be(expected);

    [Fact]
    public void Validate_Author_IsLimitedTo100Characters_AfterTrimming()
    {
        QuoteValidator.Validate($"  {new string('a', 100)}  ", "Text").Should().BeEmpty();
        QuoteValidator.Validate(new string('a', 101), "Text").Should().ContainKey("author");
    }

    [Fact]
    public void Validate_Text_IsLimitedTo1000Characters()
    {
        QuoteValidator.Validate("Author", new string('a', 1000)).Should().BeEmpty();
        QuoteValidator.Validate("Author", new string('a', 1001)).Should().ContainKey("text");
    }

    [Theory]
    [InlineData("100% <b>“fine”</b>; {really}\r\n\tyes 😀", true)]
    [InlineData("null\0byte", false)]
    [InlineData("escape\u001b[31m", false)]
    public void Validate_Text_AllowsSymbolsAndLineBreaks_ButNoControlCharacters(
        string text, bool valid) =>
        QuoteValidator.Validate("Author", text).ContainsKey("text").Should().Be(!valid);

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "  ")]
    [InlineData("100% [x] a_b;", " Albert Einstein ")]
    public void ValidateFilters_ValidOrBlank_ReturnsNoErrors(string? search, string? author) =>
        QuoteValidator.ValidateFilters(search, author).Should().BeEmpty();

    [Fact]
    public void ValidateFilters_ReportsEveryInvalidFilter() =>
        QuoteValidator.ValidateFilters(new string('a', 101), "<x>")
            .Keys.Should().BeEquivalentTo("search", "author");

    [Fact]
    public void ValidateFilters_RejectsControlCharactersInSearch() =>
        QuoteValidator.ValidateFilters("a\0b", null).Should().ContainKey("search");

    [Fact]
    public void Collection_RejectsSpecialCharactersInItsName()
    {
        var act = () => new Collection("<script>", "user1", "issuer1");

        act.Should().Throw<ArgumentException>().WithMessage("Name can only contain*");
    }
}
