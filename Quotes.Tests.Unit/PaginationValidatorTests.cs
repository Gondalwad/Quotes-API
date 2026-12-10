using FluentAssertions;
using QuotesApi.Validators;

public class PaginationValidatorTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 100)]
    [InlineData(2, 10)]
    [InlineData(int.MaxValue, 1)]
    public void Validate_WithValidPagination_ReturnsNoErrors(
        int page, int size)
    {
        // Arrange
        // Inputs supplied by InlineData.

        // Act
        var result = PaginationValidator.Validate(page, size);

        // Assert
        result.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_WithInvalidPage_ReturnsPageError(int page)
    {
        // Arrange
        int size = 10;

        // Act
        var result = PaginationValidator.Validate(page, size);

        // Assert
        result["page"].Should().Contain(
            "Page must be at least 1.");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(101)]
    public void Validate_WithInvalidSize_ReturnsSizeError(int size)
    {
        // Arrange
        int page = 1;

        // Act
        var result = PaginationValidator.Validate(page, size);

        // Assert
        result["size"].Should().Contain(
            "Size must be between 1 and 100.");
    }

    [Fact]
    public void Validate_WithOffsetOverflow_ReturnsPageError()
    {
        // Arrange
        int page = int.MaxValue;
        int size = 100;

        // Act
        var result = PaginationValidator.Validate(page, size);

        // Assert
        result["page"].Should().Contain(
            "Page offset is too large.");
    }

    [Fact]
    public void Validate_WithBothInputsInvalid_ReturnsBothErrors()
    {
        // Arrange
        int page = 0;
        int size = 0;

        // Act
        var result = PaginationValidator.Validate(page, size);

        // Assert
        result.Should().HaveCount(2);
        result.Should().ContainKey("page");
        result.Should().ContainKey("size");
    }
}