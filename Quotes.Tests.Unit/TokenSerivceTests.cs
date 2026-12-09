using FluentAssertions;
using NSubstitute;
using Microsoft.Extensions.Configuration;
using QuotesApi.Models;
using QuotesApi.Services;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;

public class TokenServiceTests
{
    private static IConfiguration CreateConfiguration(
        int expiryDays = 7, int expiryMinutes = 15)
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Key"] = Convert.ToBase64String(
                    RandomNumberGenerator.GetBytes(32)),
                ["Jwt:Issuer"] = "QuotesApi",
                ["Jwt:Audience"] = "QuotesApi",
                ["Jwt:ExpiryMinutes"] = expiryMinutes.ToString(),
                ["Jwt:RefreshTokenExpiryDays"] = expiryDays.ToString()
            })
            .Build();
    }

    [Fact]
    public void GenerateRefreshToken_WhenCalled_Returns32RandomBytes()
    {
        // Arrange
        var clock = Substitute.For<IClock>();
        var sut = new TokenService(CreateConfiguration(), clock);

        // Act
        var result = sut.GenerateRefreshToken();

        // Assert
        Convert.FromBase64String(result).Should().HaveCount(32);
    }

    [Fact]
    public void GenerateRefreshToken_WhenCalledTwice_ReturnsDifferentTokens()
    {
        // Arrange
        var clock = Substitute.For<IClock>();
        var sut = new TokenService(CreateConfiguration(), clock);

        // Act
        var first = sut.GenerateRefreshToken();
        var second = sut.GenerateRefreshToken();

        // Assert
        first.Should().NotBe(second);
    }

    [Fact]
    public void HashToken_WithKnownInput_ReturnsExpectedHash()
    {
        // Arrange
        var clock = Substitute.For<IClock>();
        var sut = new TokenService(CreateConfiguration(), clock);

        // Act
        var result = sut.HashToken("abc");

        // Assert
        result.Should().Be(
            "BA7816BF8F01CFEA414140DE5DAE2223" +
            "B00361A396177A9CB410FF61F20015AD");
    }

    [Fact]
    public void HashToken_WithSameInput_ReturnsSameHash()
    {
        // Arrange
        var clock = Substitute.For<IClock>();
        var sut = new TokenService(CreateConfiguration(), clock);

        // Act
        var first = sut.HashToken("token");
        var second = sut.HashToken("token");

        // Assert
        first.Should().Be(second);
    }

    [Fact]
    public void HashToken_WithDifferentInputs_ReturnsDifferentHashes()
    {
        // Arrange
        var clock = Substitute.For<IClock>();
        var sut = new TokenService(CreateConfiguration(), clock);

        // Act
        var first = sut.HashToken("token1");
        var second = sut.HashToken("token2");

        // Assert
        first.Should().NotBe(second);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(30)]
    public void CreateRefreshToken_WithValidExpiry_SetsExpectedExpiration(
        int days)
    {
        // Arrange
        var now = new DateTimeOffset(
            2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);

        var sut = new TokenService(
            CreateConfiguration(expiryDays: days), clock);

        var familyId = Guid.NewGuid();

        // Act
        var result = sut.CreateRefreshToken(
            1, "raw-token", familyId);

        // Assert
        result.ExpiresAt.Should().Be(now.UtcDateTime.AddDays(days));
        result.UserId.Should().Be(1);
        result.FamilyId.Should().Be(familyId);
        result.Token.Should().Be(sut.HashToken("raw-token"));
        result.Token.Should().NotBe("raw-token");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void CreateRefreshToken_WithInvalidExpiry_ThrowsException(
        int days)
    {
        // Arrange
        var clock = Substitute.For<IClock>();
        var sut = new TokenService(
            CreateConfiguration(expiryDays: days), clock);

        // Act
        Action act = () => sut.CreateRefreshToken(
            1, "raw-token", Guid.NewGuid());

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage(
                "Jwt:RefreshTokenExpiryDays must be configured to a positive value.");
    }

    [Fact]
    public void GenerateAccessToken_WithValidUser_ContainsExpectedClaims()
    {
        // Arrange
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(new DateTimeOffset(
            2026, 12, 9, 10, 0, 0, TimeSpan.Zero));

        var sut = new TokenService(CreateConfiguration(), clock);

        var user = new User
        {
            Id = 10,
            Email = "test@example.com"
        };

        // Act
        var result = sut.GenerateAccessToken(user);
        var token = new JwtSecurityTokenHandler().ReadJwtToken(result);

        // Assert
        token.Subject.Should().Be("10");
        token.Issuer.Should().Be("QuotesApi");
        token.Audiences.Should().Contain("QuotesApi");

        token.Claims.Should().Contain(c =>
            c.Type == "email" && c.Value == user.Email);

        token.Claims.Should().Contain(c =>
            c.Type == "scope" &&
            c.Value == "quotes.write collections.write");

        token.Claims.Should().Contain(c =>
            c.Type == "jti");
    }

    [Fact]
    public void GenerateAccessToken_WithFakeClock_SetsExpectedExpiration()
    {
        // Arrange
        var now = new DateTimeOffset(
            2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);

        var sut = new TokenService(
            CreateConfiguration(expiryMinutes: 15), clock);

        var user = new User
        {
            Id = 1,
            Email = "test@example.com"
        };

        // Act
        var result = sut.GenerateAccessToken(user);
        var token = new JwtSecurityTokenHandler().ReadJwtToken(result);

        // Assert
        token.ValidTo.Should().Be(now.UtcDateTime.AddMinutes(15));
    }
}