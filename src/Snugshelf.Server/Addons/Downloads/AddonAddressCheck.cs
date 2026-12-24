using System.Net;
using System.Net.Sockets;
using Snugshelf.Metadata.Http;

namespace Snugshelf.Server.Addons.Downloads;

/// <summary>
/// Name resolution and the address rules of addon downloads (work package scope item 6). Tests replace it to map host
/// names to addresses without a network; the rules stay those of <see cref="AddonAddressCheck"/>.
/// </summary>
public interface IAddonAddressCheck
{
    /// <summary>The addresses of <paramref name="host"/>; an IP literal is its own address.</summary>
    Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken);

    /// <summary>Never connected to: loopback, link-local, cloud metadata, unspecified, multicast (<see cref="AddressPolicy"/>).</summary>
    bool IsBlocked(IPAddress address);

    /// <summary>A private or shared network: 10/8, 172.16/12, 192.168/16, 100.64/10, fc00::/7 and their IPv4-mapped forms.</summary>
    bool IsPrivate(IPAddress address);
}

/// <summary>DNS through <see cref="Dns"/>, the block list of <see cref="AddressPolicy"/> and the private ranges.</summary>
public class AddonAddressCheck : IAddonAddressCheck
{
    public virtual async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(host);
        if (IPAddress.TryParse(host, out var literal))
            return [literal];
        return await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
    }

    public bool IsBlocked(IPAddress address) => AddressPolicy.IsBlocked(address);

    public bool IsPrivate(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return b[0] == 10
                || (b[0] == 172 && (b[1] & 0xF0) == 16)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 100 && (b[1] & 0xC0) == 64);
        }
        return address.AddressFamily == AddressFamily.InterNetworkV6 && (b[0] & 0xFE) == 0xFC;
    }
}
