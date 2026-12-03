using System.Net;
using System.Net.Sockets;
using Snugshelf.Server.Configuration;

namespace Snugshelf.Server.Http;

/// <summary>
/// Die Netz-Einstellungen aus §11 als geparste Listen: <c>Http:TrustedProxies</c> (wessen Forwarded-Header gelten),
/// <c>Http:LocalNetworks</c> (lokal für Limits und <c>MaxRemoteBitrate</c>) und <c>Admin:AllowedNetworks</c>.
/// Geprüft wird immer die Client-Adresse nach den Forwarded-Headern, also <c>Connection.RemoteIpAddress</c>.
/// Nimmt <see cref="SettingsLoadResult"/>, weil der OpenAPI-Export den Host ohne gültige Einstellungen baut.
/// </summary>
public sealed class NetworkPolicy
{
    public NetworkPolicy(SettingsLoadResult settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var s = settings.Settings;
        TrustedProxies = Parse(s?.Http.TrustedProxies);
        LocalNetworks = Parse(s?.Http.LocalNetworks);
        AdminAllowedNetworks = Parse(s?.Admin.AllowedNetworks);
    }

    public IReadOnlyList<IPNetwork> TrustedProxies { get; }

    public IReadOnlyList<IPNetwork> LocalNetworks { get; }

    public IReadOnlyList<IPNetwork> AdminAllowedNetworks { get; }

    public bool HasTrustedProxies => TrustedProxies.Count > 0;

    /// <summary>
    /// Lokal ist Loopback und jede Adresse aus <c>Http:LocalNetworks</c>. Leer heißt: nur Loopback. Private Bereiche gelten
    /// nicht von selbst als lokal, denn hinter einem Proxy ohne <c>Http:TrustedProxies</c> käme sonst jeder von dort.
    /// </summary>
    public bool IsLocal(IPAddress? address)
    {
        if (address is null)
            return false;
        address = Normalize(address);
        return IPAddress.IsLoopback(address) || Contains(LocalNetworks, address);
    }

    /// <summary>Admin-Funktionen aus dieser Adresse? Ohne <c>Admin:AllowedNetworks</c> immer, ohne bekannte Adresse dann nie.</summary>
    public bool IsAdminAllowed(IPAddress? address) =>
        AdminAllowedNetworks.Count == 0 || (address is not null && Contains(AdminAllowedNetworks, Normalize(address)));

    /// <summary>IPv4 in IPv6 (<c>::ffff:10.0.0.1</c>, Dual-Stack-Socket) als IPv4, damit IPv4-Netze passen.</summary>
    public static IPAddress Normalize(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }

    /// <summary>
    /// Schlüssel für Limits je Adresse: IPv4 voll, IPv6 als /64. Ein Anschluss bekommt meist ein ganzes /64, sonst
    /// wechselte ein Angreifer für jeden Versuch die Adresse.
    /// </summary>
    public static string PartitionKey(IPAddress? address)
    {
        if (address is null)
            return "unknown";
        address = Normalize(address);
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address.ToString();
        return new IPNetwork(address, 64).BaseAddress + "/64";
    }

    /// <summary>
    /// Address as shown to a person and stored with a device code (D138): IPv4-mapped IPv6 as IPv4, IPv6 without scope
    /// id, at most 45 characters; <c>unknown</c> without an address.
    /// </summary>
    public static string DisplayAddress(IPAddress? address)
    {
        if (address is null)
            return "unknown";
        address = Normalize(address);
        if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0)
            address = new IPAddress(address.GetAddressBytes());
        var text = address.ToString();
        return text.Length <= MaxDisplayAddressLength ? text : text[..MaxDisplayAddressLength];
    }

    public const int MaxDisplayAddressLength = 45;

    private static bool Contains(IReadOnlyList<IPNetwork> networks, IPAddress address)
    {
        foreach (var network in networks)
        {
            if (network.Contains(address))
                return true;
        }
        return false;
    }

    private static List<IPNetwork> Parse(string? value)
    {
        var result = new List<IPNetwork>();
        foreach (var entry in SettingList.Split(value))
        {
            // Ungültige Einträge hat Startschritt 1 schon gemeldet.
            if (SettingList.TryParseNetwork(entry, out var network))
                result.Add(network);
        }
        return result;
    }
}
