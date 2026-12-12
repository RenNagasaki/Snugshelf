using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Snugshelf.Core.Entities;

namespace Snugshelf.Integrations.YouTube;

/// <summary>One video of a channel feed.</summary>
public sealed record YouTubeFeedEntry(string VideoId, string Title, DateTimeOffset PublishedAt);

/// <summary>A channel RSS (Atom) feed: channel id and title, the listed videos.</summary>
public sealed record YouTubeFeed(string? ChannelId, string Title, IReadOnlyList<YouTubeFeedEntry> Entries);

/// <summary>
/// Reads <c>https://www.youtube.com/feeds/videos.xml?channel_id=</c> (Atom with the <c>yt</c> namespace). No DTD, no
/// external entities. Entries without a valid video id or publish date are skipped; a document that is not an Atom feed
/// is malformed (<c>null</c>).
/// </summary>
public static class YouTubeFeedParser
{
    public const int MaxEntries = 100;

    public const long MaxCharacters = 4 * 1024 * 1024;

    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";
    private static readonly XNamespace Yt = "http://www.youtube.com/xml/schemas/2015";

    public static YouTubeFeed? Parse(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        XDocument document;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxCharacters,
            };
            using var reader = XmlReader.Create(stream, settings);
            document = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }
        var root = document.Root;
        if (root is null || root.Name != Atom + "feed")
            return null;
        var channelId = root.Element(Yt + "channelId")?.Value.Trim();
        if (channelId is not null && !YouTubeChannelInput.IsChannelId(channelId))
            channelId = null;
        var title = Clip(root.Element(Atom + "title")?.Value) ?? Clip(root.Element(Atom + "author")?.Element(Atom + "name")?.Value);
        var entries = new List<YouTubeFeedEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in root.Elements(Atom + "entry"))
        {
            if (entries.Count >= MaxEntries)
                break;
            var videoId = entry.Element(Yt + "videoId")?.Value.Trim();
            if (!YouTubeChannelInput.IsVideoId(videoId) || !seen.Add(videoId!))
                continue;
            if (!DateTimeOffset.TryParse(entry.Element(Atom + "published")?.Value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var published))
                continue;
            entries.Add(new YouTubeFeedEntry(videoId!, Clip(entry.Element(Atom + "title")?.Value) ?? videoId!, published.ToUniversalTime()));
        }
        return new YouTubeFeed(channelId, title ?? channelId ?? "", entries);
    }

    private static string? Clip(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        return text.Length <= YouTubeChannel.MaxTitleLength ? text : text[..YouTubeChannel.MaxTitleLength];
    }
}
