using System.Net;

namespace Snugshelf.Server.Configuration;

/// <summary>Listen-Einstellungen (Netze, Origins): ein Text, getrennt durch Komma oder Semikolon.</summary>
public static class SettingList
{
    public static IReadOnlyList<string> Split(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Eine IP-Adresse gilt als Netz mit voller Präfixlänge.</summary>
    public static bool TryParseNetwork(string value, out IPNetwork network)
    {
        if (IPNetwork.TryParse(value, out network))
            return true;
        if (IPAddress.TryParse(value, out var address))
        {
            network = new IPNetwork(address, address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? 128 : 32);
            return true;
        }
        return false;
    }
}
