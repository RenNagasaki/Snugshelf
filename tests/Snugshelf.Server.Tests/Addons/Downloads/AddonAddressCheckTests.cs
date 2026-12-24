using System.Net;
using Snugshelf.Server.Addons.Downloads;

namespace Snugshelf.Server.Tests.Addons.Downloads;

public sealed class AddonAddressCheckTests
{
    private readonly AddonAddressCheck _check = new();

    [Theory]
    [InlineData("10.0.0.0")]
    [InlineData("10.255.255.255")]
    [InlineData("172.16.0.0")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.0.0")]
    [InlineData("192.168.255.255")]
    [InlineData("100.64.0.0")]
    [InlineData("100.127.255.255")]
    [InlineData("fc00::")]
    [InlineData("fdff:ffff:ffff:ffff:ffff:ffff:ffff:ffff")]
    [InlineData("::ffff:10.1.2.3")]
    [InlineData("::ffff:172.20.0.1")]
    [InlineData("::ffff:192.168.1.1")]
    [InlineData("::ffff:100.100.0.1")]
    public void Private_ranges_and_their_ipv4_mapped_forms_are_private(string address) =>
        Assert.True(_check.IsPrivate(IPAddress.Parse(address)));

    [Theory]
    [InlineData("9.255.255.255")]
    [InlineData("11.0.0.0")]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.0")]
    [InlineData("192.167.255.255")]
    [InlineData("192.169.0.0")]
    [InlineData("100.63.255.255")]
    [InlineData("100.128.0.0")]
    [InlineData("fbff:ffff::1")]
    [InlineData("fe00::1")]
    [InlineData("2001:db8::1")]
    [InlineData("::ffff:8.8.8.8")]
    [InlineData("8.8.8.8")]
    public void Addresses_next_to_the_ranges_are_not_private(string address) =>
        Assert.False(_check.IsPrivate(IPAddress.Parse(address)));

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("169.254.10.10", true)]
    [InlineData("fe80::1", true)]
    [InlineData("169.254.169.254", true)]
    [InlineData("224.0.0.1", true)]
    [InlineData("10.0.0.1", false)]
    [InlineData("93.184.216.34", false)]
    public void Blocked_follows_the_address_policy(string address, bool blocked) =>
        Assert.Equal(blocked, _check.IsBlocked(IPAddress.Parse(address)));

    [Fact]
    public async Task An_ip_literal_resolves_to_itself()
    {
        var addresses = await _check.ResolveAsync("192.0.2.7", TestContext.Current.CancellationToken);

        Assert.Equal([IPAddress.Parse("192.0.2.7")], addresses);
    }
}
