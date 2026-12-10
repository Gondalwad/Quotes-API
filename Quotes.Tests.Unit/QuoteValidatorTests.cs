using FluentAssertions;
using QuotesApi.Validators;

public class QuoteValidatorTests
{
    [Fact]
    public void Validate_WithValidInput_ReturnsNoErrors()
    {
        // Arrange
        string author = "Steve Jobs";
        string text = "Stay hungry";

        // Act
        var result = QuoteValidator.Validate(author, text);

        // Assert
        result.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_WithInvalidAuthor_ReturnsAuthorError(
        string? author)
    {
        // Arrange
        string text = "Stay hungry";

        // Act
        var result = QuoteValidator.Validate(author, text);

        // Assert
        result.Should().ContainKey("author");
        result.Should().HaveCount(1);
        result["author"].Should().Contain("Author is required.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_WithInvalidText_ReturnsTextError(
        string? text)
    {
        // Arrange
        string author = "Steve Jobs";

        // Act
        var result = QuoteValidator.Validate(author, text);

        // Assert
        result.Should().ContainKey("text");
        result.Should().HaveCount(1);
    }

    [Fact]
    public void Validate_WithBothFieldsInvalid_ReturnsBothErrors()
    {
        // Arrange
        string author = "";
        string text = "";

        // Act
        var result = QuoteValidator.Validate(author, text);

        // Assert
        result.Should().HaveCount(2);
        result.Should().ContainKey("author");
        result.Should().ContainKey("text");
    }
}