using System.Globalization;
using System.Text;
using System.Xml;

namespace Snugshelf.Server.Iptv;

/// <summary>
/// The XMLTV guide for IPTV clients (work package m6-iptv, Scope 1): channels by number, programmes by channel number
/// then start, times in UTC as <c>yyyyMMddHHmmss +0000</c>, characters invalid in XML 1.0 removed from every text.
/// Programmes of a channel not in the list are left out, so every <c>channel</c> attribute resolves.
/// </summary>
public static class XmltvWriter
{
    private static readonly XmlWriterSettings Settings = new()
    {
        Async = true,
        Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        CloseOutput = false,
    };

    public static async Task WriteAsync(
        Stream stream,
        IEnumerable<IptvChannel> channels,
        IEnumerable<IptvProgramme> programmes,
        IptvUrls urls,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(programmes);
        ArgumentNullException.ThrowIfNull(urls);

        var ordered = channels.OrderBy(c => c.Number).ThenBy(c => c.Id).ToList();
        var numbers = new Dictionary<Guid, int>();
        foreach (var channel in ordered)
            numbers.TryAdd(channel.Id, channel.Number);

        await using var xml = XmlWriter.Create(stream, Settings);
        await xml.WriteStartDocumentAsync();
        await xml.WriteStartElementAsync(null, "tv", null);
        await xml.WriteAttributeStringAsync(null, "generator-info-name", null, "Snugshelf");

        foreach (var channel in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await WriteChannelAsync(xml, channel, urls);
        }

        var sorted = programmes
            .Where(p => numbers.ContainsKey(p.ChannelId))
            .OrderBy(p => numbers[p.ChannelId])
            .ThenBy(p => p.ChannelId)
            .ThenBy(p => p.StartsAt)
            .ThenBy(p => p.ProgramId);
        foreach (var programme in sorted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await WriteProgrammeAsync(xml, programme);
        }

        await xml.WriteEndElementAsync();
        await xml.WriteEndDocumentAsync();
        await xml.FlushAsync();
    }

    private static async Task WriteChannelAsync(XmlWriter xml, IptvChannel channel, IptvUrls urls)
    {
        await xml.WriteStartElementAsync(null, "channel", null);
        await xml.WriteAttributeStringAsync(null, "id", null, channel.Id.ToString("N"));
        await xml.WriteElementStringAsync(null, "display-name", null, XmlText(channel.Name));
        await xml.WriteElementStringAsync(null, "display-name", null, channel.Number.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrEmpty(channel.LogoHash))
        {
            await xml.WriteStartElementAsync(null, "icon", null);
            await xml.WriteAttributeStringAsync(null, "src", null, XmlText(urls.Logo(channel.Id, channel.LogoHash)));
            await xml.WriteEndElementAsync();
        }
        await xml.WriteEndElementAsync();
    }

    // Child order follows the XMLTV DTD: title, sub-title, desc, date, category, episode-num.
    private static async Task WriteProgrammeAsync(XmlWriter xml, IptvProgramme programme)
    {
        await xml.WriteStartElementAsync(null, "programme", null);
        await xml.WriteAttributeStringAsync(null, "start", null, Time(programme.StartsAt));
        await xml.WriteAttributeStringAsync(null, "stop", null, Time(programme.EndsAt));
        await xml.WriteAttributeStringAsync(null, "channel", null, programme.ChannelId.ToString("N"));
        await xml.WriteElementStringAsync(null, "title", null, XmlText(programme.Title));
        if (!string.IsNullOrEmpty(programme.SubTitle))
            await xml.WriteElementStringAsync(null, "sub-title", null, XmlText(programme.SubTitle));
        if (!string.IsNullOrEmpty(programme.Description))
            await xml.WriteElementStringAsync(null, "desc", null, XmlText(programme.Description));
        if (programme.Year is { } year)
            await xml.WriteElementStringAsync(null, "date", null, year.ToString(CultureInfo.InvariantCulture));
        if (programme.Category is { } category)
        {
            await xml.WriteStartElementAsync(null, "category", null);
            await xml.WriteAttributeStringAsync(null, "lang", null, "en");
            await xml.WriteStringAsync(category == IptvCategory.Movie ? "Movie" : "Series");
            await xml.WriteEndElementAsync();
        }
        if (XmltvNs(programme.Season, programme.Episode) is { } xmltvNs)
            await WriteEpisodeNumAsync(xml, "xmltv_ns", xmltvNs);
        if (programme is { Season: { } season and >= 0, Episode: { } episode and >= 0 })
            await WriteEpisodeNumAsync(xml, "onscreen", string.Create(CultureInfo.InvariantCulture, $"S{season:00}E{episode:00}"));
        await xml.WriteEndElementAsync();
    }

    private static async Task WriteEpisodeNumAsync(XmlWriter xml, string system, string value)
    {
        await xml.WriteStartElementAsync(null, "episode-num", null);
        await xml.WriteAttributeStringAsync(null, "system", null, system);
        await xml.WriteStringAsync(value);
        await xml.WriteEndElementAsync();
    }

    // xmltv_ns counts from zero, so a season 0 (specials) or an episode 0 has no xmltv_ns part.
    private static string? XmltvNs(int? season, int? episode)
    {
        var seasonPart = season is >= 1 ? (season.Value - 1).ToString(CultureInfo.InvariantCulture) : "";
        var episodePart = episode is >= 1 ? (episode.Value - 1).ToString(CultureInfo.InvariantCulture) : "";
        if (seasonPart.Length == 0 && episodePart.Length == 0)
            return null;
        return seasonPart + "." + episodePart + ".";
    }

    private static string Time(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + " +0000";

    private static string XmlText(string value)
    {
        var text = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (XmlConvert.IsXmlChar(c))
            {
                text.Append(c);
            }
            else if (i + 1 < value.Length && XmlConvert.IsXmlSurrogatePair(value[i + 1], c))
            {
                text.Append(c).Append(value[i + 1]);
                i++;
            }
        }
        return text.Length == value.Length ? value : text.ToString();
    }
}
