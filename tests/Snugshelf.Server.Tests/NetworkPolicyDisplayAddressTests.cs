using System.Net;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Tests;

/// <summary>The address a device code shows on the approval page (D138).</summary>
public sealed class NetworkPolicyDisplayAddressTests
{
    [Theory]
    [InlineData("198.51.100.7", "198.51.100.7")]
    [InlineData("::ffff:198.51.100.7", "198.51.100.7")]
    [InlineData("fe80::1%4", "fe80::1")]
    [InlineData("2001:db8:1:2:aaaa::1", "2001:db8:1:2:aaaa::1")]
    [InlineData("2001:0db8:0000:0000:0000:0000:0000:0001", "2001:db8::1")]
    public void Display_address_is_normalized_without_scope_id(string address, string expected) =>
        Assert.Equal(expected, NetworkPolicy.DisplayAddress(IPAddress.Parse(address)));

    [Fact]
    public void Display_address_without_an_address_is_unknown() =>
        Assert.Equal("unknown", NetworkPolicy.DisplayAddress(null));

    [Fact]
    public void Display_address_never_exceeds_45_characters()
    {
        var longest = NetworkPolicy.DisplayAddress(IPAddress.Parse("ffff:ffff:ffff:ffff:ffff:ffff:ffff:fffe%123456"));

        Assert.Equal("ffff:ffff:ffff:ffff:ffff:ffff:ffff:fffe", longest);
        Assert.True(longest.Length <= NetworkPolicy.MaxDisplayAddressLength);
    }
}
