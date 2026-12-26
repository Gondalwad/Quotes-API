using System.Net;
using FluentAssertions;
using QuotesApi.Extensions;

public class RateLimitClientKeyTests
{
    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]              // same IPv4 client
    [InlineData("2001:db8:1:2:aaaa::1", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2:bbbb::9", "2001:db8:1:2::/64")]      // same /64 network
    [InlineData("2001:db8:1:3::1", "2001:db8:1:3::/64")]
    public void GetClientKey_IdentifiesTheClient(string address, string expected) =>
        RateLimitingExtensions.GetClientKey(IPAddress.Parse(address)).Should().Be(expected);

    [Fact]
    public void GetClientKey_WithoutAnAddress_UsesOneSharedKey() =>
        RateLimitingExtensions.GetClientKey(null).Should().Be("unknown");
}
