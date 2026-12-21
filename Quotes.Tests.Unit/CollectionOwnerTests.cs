using System.Security.Claims;
using FluentAssertions;
using QuotesApi.Features.Collections;

public class CollectionOwnerTests
{
    private static ClaimsPrincipal Principal(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(
            claims.Select(c => new Claim(c.Type, c.Value)), "Test"));

    [Fact]
    public void FromPrincipal_WithSubAndIss_ReturnsOwner()
    {
        var owner = CollectionOwner.FromPrincipal(
            Principal(("sub", "user-1"), ("iss", "https://issuer.example")));

        owner.Should().NotBeNull();
        owner!.Subject.Should().Be("user-1");
        owner.Issuer.Should().Be("https://issuer.example");
    }

    [Fact]
    public void FromPrincipal_WithoutIss_ReturnsNull()
    {
        CollectionOwner.FromPrincipal(Principal(("sub", "user-1")))
            .Should().BeNull();
    }

    [Fact]
    public void FromPrincipal_WithoutSub_ReturnsNull()
    {
        CollectionOwner.FromPrincipal(Principal(("iss", "https://issuer.example")))
            .Should().BeNull();
    }

    [Theory]
    [InlineData("", "https://issuer.example")]
    [InlineData("   ", "https://issuer.example")]
    [InlineData("user-1 ", "https://issuer.example")]
    [InlineData(" user-1", "https://issuer.example")]
    [InlineData("user-1", "https://issuer.example ")]
    public void FromPrincipal_WithBlankOrPaddedClaims_ReturnsNull(string sub, string iss)
    {
        // SQL Server ignores trailing spaces in '=', so padded values must
        // never be stored or used as an owner filter.
        CollectionOwner.FromPrincipal(Principal(("sub", sub), ("iss", iss)))
            .Should().BeNull();
    }

    [Fact]
    public void Constructor_WithPaddedSubject_Throws()
    {
        var act = () => new CollectionOwner("user-1 ", "https://issuer.example");

        act.Should().Throw<ArgumentException>();
    }
}
