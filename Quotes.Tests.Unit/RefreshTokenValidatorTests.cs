using FluentAssertions;
using NSubstitute;
using QuotesApi.Models;
using QuotesApi.Services;

public class RefreshTokenValidatorTests
{
    [Fact]
    public void Validate_WithMissingToken_ReturnsNotFound()
    {
        // Arrange
        var clock = Substitute.For<IClock>();
        var sut = new RefreshTokenValidator(clock);

        // Act
        var result = sut.Validate(null);

        // Assert
        result.Should().Be(RefreshTokenStatus.NotFound);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Validate_WithReplacedToken_ReturnsReused(
        bool revoked, bool expired)
    {
        // Arrange
        var now = new DateTimeOffset(
            2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);

        var sut = new RefreshTokenValidator(clock);

        var token = new RefreshToken
        {
            ReplacedByToken = "replacement-hash",
            RevokedAt = revoked ? now.UtcDateTime : null,
            ExpiresAt = expired
                ? now.UtcDateTime.AddMinutes(-1)
                : now.UtcDateTime.AddMinutes(1)
        };

        // Act
        var result = sut.Validate(token);

        // Assert
        result.Should().Be(RefreshTokenStatus.Reused);
    }

    [Fact]
    public void Validate_WithRevokedToken_ReturnsRevoked()
    {
        // Arrange
        var now = DateTimeOffset.Parse("2026-12-09T10:00:00Z");
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);

        var sut = new RefreshTokenValidator(clock);

        var token = new RefreshToken
        {
            RevokedAt = now.UtcDateTime,
            ExpiresAt = now.UtcDateTime.AddDays(1)
        };

        // Act
        var result = sut.Validate(token);

        // Assert
        result.Should().Be(RefreshTokenStatus.Revoked);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Validate_WithExpiredToken_ReturnsExpired(int minutes)
    {
        // Arrange
        var now = DateTimeOffset.Parse("2026-12-09T10:00:00Z");
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);

        var sut = new RefreshTokenValidator(clock);

        var token = new RefreshToken
        {
            ExpiresAt = now.UtcDateTime.AddMinutes(minutes)
        };

        // Act
        var result = sut.Validate(token);

        // Assert
        result.Should().Be(RefreshTokenStatus.Expired);
    }

    [Fact]
    public void Validate_WithActiveToken_ReturnsValid()
    {
        // Arrange
        var now = DateTimeOffset.Parse("2026-12-09T10:00:00Z");
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);

        var sut = new RefreshTokenValidator(clock);

        var token = new RefreshToken
        {
            ExpiresAt = now.UtcDateTime.AddDays(7)
        };

        // Act
        var result = sut.Validate(token);

        // Assert
        result.Should().Be(RefreshTokenStatus.Valid);
    }
}