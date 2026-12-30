using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Snugshelf.Addons.Abstractions.Metadata;

namespace Snugshelf.Addons.Nfo;

/// <summary>
/// Reads Kodi NFO files (<c>movie</c>, <c>tvshow</c>, <c>season</c>, <c>episodedetails</c>) as Sonarr, Radarr, Jellyfin and
/// tinyMediaManager write them. No DTD and no external entities (XXE), at most 1 MB. Kodi allows a URL line after the root
/// element, so only the first element is read.
/// </summary>
internal static class NfoReader
{
    public const int MaxBytes = 1024 * 1024;

    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        ConformanceLevel = ConformanceLevel.Fragment,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        MaxCharactersInDocument = MaxBytes,
        Async = true,
    };

    /// <summary><c>null</c> when the file is missing, too large or no NFO file.</summary>
    public static async Task<MetadataResult?> TryReadAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxBytes)
                return null;
            await using var stream = File.OpenRead(path);
            return await ReadAsync(stream, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static async Task<MetadataResult?> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        try
        {
            using var reader = XmlReader.Create(stream, Settings);
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.NodeType == XmlNodeType.Element)
                    return Parse((XElement)XNode.ReadFrom(reader));
            }
            return null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static MetadataResult? Parse(XElement root)
    {
        var kind = root.Name.LocalName;
        if (kind is not ("movie" or "tvshow" or "season" or "episodedetails"))
            return null;
        var releaseDate = Date(root, "premiered") ?? Date(root, "aired") ?? Date(root, "releasedate");
        return new MetadataResult
        {
            Title = Text(root, "title"),
            OriginalTitle = Text(root, "originaltitle"),
            SortTitle = Text(root, "sorttitle"),
            Year = Int(root, "year") ?? releaseDate?.Year,
            ReleaseDate = releaseDate,
            Summary = Text(root, "plot") ?? Text(root, "outline"),
            Rating = Rating(root),
            ContentRating = Text(root, "mpaa"),
            Runtime = Int(root, "runtime") is > 0 and var minutes ? TimeSpan.FromMinutes(minutes) : null,
            Genres = [.. Distinct(root.Elements("genre").SelectMany(e => e.Value.Split(" / ")).Select(Clean))],
            Tags = [.. Distinct(root.Elements("tag").Select(e => Clean(e.Value)))],
            Collection = Collection(root),
            Credits = Credits(root),
            ExternalIds = ExternalIds(root, kind),
            Images = Images(root, kind),
            SeasonNumber = Int(root, "season"),
            EpisodeNumber = Int(root, "episode"),
        };
    }

    private static MetadataCollection? Collection(XElement root) =>
        root.Element("set") is { } set && Clean(set.Element("name")?.Value ?? (set.HasElements ? null : set.Value)) is { } name
            ? new MetadataCollection(name, Clean(set.Attribute("tmdbcolid")?.Value))
            : null;

    private static List<MetadataCredit> Credits(XElement root)
    {
        var credits = new List<MetadataCredit>();
        var order = 0;
        foreach (var actor in root.Elements("actor"))
        {
            if (Clean(actor.Element("name")?.Value) is not { } name)
                continue;
            var position = int.TryParse(actor.Element("order")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var o) ? o : order;
            credits.Add(new MetadataCredit(name, MetadataCreditKinds.Actor, Clean(actor.Element("role")?.Value), position, Clean(actor.Element("tmdbid")?.Value)));
            order++;
        }
        foreach (var director in Distinct(root.Elements("director").Select(e => Clean(e.Value))))
            credits.Add(new MetadataCredit(director, MetadataCreditKinds.Director, null, order++));
        foreach (var writer in Distinct(root.Elements("credits").Select(e => Clean(e.Value))))
            credits.Add(new MetadataCredit(writer, MetadataCreditKinds.Writer, null, order++));
        return credits;
    }

    private static Dictionary<string, string> ExternalIds(XElement root, string kind)
    {
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in root.Elements("uniqueid"))
        {
            var type = id.Attribute("type")?.Value.Trim().ToLowerInvariant();
            if (type is "tmdb" or "imdb" or "tvdb")
                AddId(ids, type, Clean(id.Value));
        }
        AddId(ids, "tmdb", Text(root, "tmdbid"));
        AddId(ids, "imdb", Text(root, "imdbid") ?? Text(root, "imdb_id"));
        AddId(ids, "tvdb", Text(root, "tvdbid"));
        // Old form <id>: IMDb ids start with "tt"; for shows and episodes anything else is the TVDB id.
        if (Text(root, "id") is { } legacy)
        {
            if (legacy.StartsWith("tt", StringComparison.Ordinal))
                AddId(ids, "imdb", legacy);
            else if (kind is "tvshow" or "episodedetails")
                AddId(ids, "tvdb", legacy);
        }
        return ids;
    }

    private static void AddId(Dictionary<string, string> ids, string provider, string? value)
    {
        if (value is not null)
            ids.TryAdd(provider, value);
    }

    private static List<MetadataImage> Images(XElement root, string kind)
    {
        var images = new List<MetadataImage>();
        foreach (var thumb in root.Elements("thumb"))
        {
            var aspect = thumb.Attribute("aspect")?.Value.Trim().ToLowerInvariant();
            var target = aspect switch
            {
                "poster" => MetadataImageKinds.Poster,
                "landscape" or "fanart" => MetadataImageKinds.Backdrop,
                "clearlogo" or "logo" => MetadataImageKinds.Logo,
                null or "" => kind == "episodedetails" ? MetadataImageKinds.Thumb : MetadataImageKinds.Poster,
                _ => null,
            };
            if (target is not null && Url(thumb.Value) is { } url)
                images.Add(new MetadataImage(target, url: url));
        }
        foreach (var fanart in root.Elements("fanart").SelectMany(f => f.Elements("thumb")))
        {
            if (Url(fanart.Value) is { } url)
                images.Add(new MetadataImage(MetadataImageKinds.Backdrop, url: url));
        }
        return images;
    }

    private static int? Rating(XElement root)
    {
        var ratings = root.Element("ratings")?.Elements("rating").ToList() ?? [];
        var chosen = ratings.FirstOrDefault(r => r.Attribute("default")?.Value == "true") ?? ratings.FirstOrDefault();
        if (chosen is not null && Number(chosen.Element("value")?.Value) is { } value)
        {
            var max = Number(chosen.Attribute("max")?.Value) is > 0 and var m ? m : 10d;
            return Percent(value / max);
        }
        return Number(Text(root, "rating")) is { } plain ? Percent(plain / 10d) : null;
    }

    private static int? Percent(double fraction) => fraction is >= 0 and <= 1 ? (int)Math.Round(fraction * 100) : null;

    private static Uri? Url(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri : null;

    private static string? Text(XElement root, string name) => Clean(root.Element(name)?.Value);

    private static int? Int(XElement root, string name) =>
        int.TryParse(Text(root, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static DateOnly? Date(XElement root, string name) =>
        Text(root, name) is { Length: >= 10 } text
        && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IEnumerable<string> Distinct(IEnumerable<string?> values) =>
        values.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);
}
