using FluentAssertions;
using QuotesApi.Models;

public class QuoteTests
{
    [Fact]
    public void Create_WithValidInputs_ReturnsQuote()
    {
        // Arrange
        string author = "Steve Jobs";
        string text = "Stay hungry";
        string ownerId = "1";
        string issuer = "QuotesApi";

        // Act
        var result = Quote.Create(
            author, text, ownerId, issuer);

        // Assert
        result.Author.Should().Be(author);
        result.Text.Should().Be(text);
        result.OwnerId.Should().Be(ownerId);
        result.OwnerIssuer.Should().Be(issuer);
    }

    [Fact]
    public void Create_WithExtraWhitespace_TrimsInputs()
    {
        // Arrange
        string author = "  Steve Jobs  ";
        string text = "  Stay hungry  ";

        // Act
        var result = Quote.Create(
            author, text, "1", "QuotesApi");

        // Assert
        result.Author.Should().Be("Steve Jobs");
        result.Text.Should().Be("Stay hungry");
    }

    [Theory]
    [InlineData(null, "Text", "1", "QuotesApi", "author")]
    [InlineData("", "Text", "1", "QuotesApi", "author")]
    [InlineData(" ", "Text", "1", "QuotesApi", "author")]
    [InlineData("Author", null, "1", "QuotesApi", "text")]
    [InlineData("Author", "", "1", "QuotesApi", "text")]
    [InlineData("Author", " ", "1", "QuotesApi", "text")]
    [InlineData("Author", "Text", null, "QuotesApi", "ownerId")]
    [InlineData("Author", "Text", "", "QuotesApi", "ownerId")]
    [InlineData("Author", "Text", " ", "QuotesApi", "ownerId")]
    [InlineData("Author", "Text", "1", null, "ownerIssuer")]
    [InlineData("Author", "Text", "1", "", "ownerIssuer")]
    [InlineData("Author", "Text", "1", " ", "ownerIssuer")]
    public void Create_WithInvalidInput_ThrowsArgumentException(
        string? author,
        string? text,
        string? ownerId,
        string? issuer,
        string parameter)
    {
        // Arrange
        // Inputs supplied by InlineData.

        // Act
        Action act = () => Quote.Create(
            author, text, ownerId, issuer);

        // Assert
        act.Should().Throw<ArgumentException>()
            .WithParameterName(parameter);
    }
}