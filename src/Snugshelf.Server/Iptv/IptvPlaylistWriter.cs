using System.Globalization;
using System.Text;

namespace Snugshelf.Server.Iptv;

/// <summary>
/// The M3U channel list for IPTV clients (work package m6-iptv, Scope 1): <c>\n</c> line ends, channels by number
/// then id, attribute values with <c>"</c> replaced by <c>'</c> and control characters removed.
/// </summary>
public static class IptvPlaylistWriter
{
    public static string Write(IEnumerable<IptvChannel> channels, IptvUrls urls)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(urls);
        var guide = Attribute(urls.Guide());
        var text = new StringBuilder();
        text.Append("#EXTM3U url-tvg=\"").Append(guide).Append("\" x-tvg-url=\"").Append(guide).Append("\"\n");
        foreach (var channel in channels.OrderBy(c => c.Number).ThenBy(c => c.Id))
        {
            var name = Attribute(channel.Name);
            text.Append("#EXTINF:-1 tvg-id=\"").Append(channel.Id.ToString("N"))
                .Append("\" tvg-chno=\"").Append(channel.Number.ToString(CultureInfo.InvariantCulture))
                .Append("\" tvg-name=\"").Append(name).Append('"');
            if (!string.IsNullOrEmpty(channel.LogoHash))
                text.Append(" tvg-logo=\"").Append(Attribute(urls.Logo(channel.Id, channel.LogoHash))).Append('"');
            text.Append(" group-title=\"Snugshelf\",").Append(WithoutControlCharacters(channel.Name)).Append('\n');
            text.Append("#KODIPROP:inputstream=inputstream.adaptive\n");
            text.Append("#KODIPROP:mimetype=application/vnd.apple.mpegurl\n");
            text.Append(WithoutControlCharacters(urls.Stream(channel.Id))).Append('\n');
        }
        return text.ToString();
    }

    private static string Attribute(string value) => WithoutControlCharacters(value).Replace('"', '\'');

    private static string WithoutControlCharacters(string value)
    {
        if (!value.Any(char.IsControl))
            return value;
        return string.Concat(value.Where(c => !char.IsControl(c)));
    }
}
