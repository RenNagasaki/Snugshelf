using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Providers;

using Snugshelf.Metadata.Providers.Tmdb;

namespace Snugshelf.Metadata.Providers.Nfo;

/// <summary>
/// Liest Kodi-NFO-Dateien (<c>movie</c>, <c>tvshow</c>, <c>season</c>, <c>episodedetails</c>), wie Sonarr, Radarr,
/// Jellyfin und tinyMediaManager sie schreiben. Ohne DTD und externe Entitäten (XXE), höchstens 1 MB. Kodi erlaubt
/// hinter dem Wurzelelement eine URL-Zeile, gelesen wird nur das erste Element.
/// </summary>
public static class NfoReader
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

    /// <summary><c>null</c>, wenn die Datei fehlt, zu groß oder kein NFO ist.</summary>
    public static async Task<MetadataRecord?> TryReadAsync(string path, CancellationToken cancellationToken)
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

    public static async Task<MetadataRecord?> ReadAsync(Stream stream, CancellationToken cancellationToken)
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

    private static MetadataRecord? Parse(XElement root)
    {
        var kind = root.Name.LocalName;
        if (kind is not ("movie" or "tvshow" or "season" or "episodedetails"))
            return null;
        var record = new MetadataRecord
        {
            Title = Text(root, "title"),
            OriginalTitle = Text(root, "originaltitle"),
            SortTitle = Text(root, "sorttitle"),
            Year = Int(root, "year"),
            ReleaseDate = Date(root, "premiered") ?? Date(root, "aired") ?? Date(root, "releasedate"),
            Summary = Text(root, "plot") ?? Text(root, "outline"),
            ContentRating = Text(root, "mpaa"),
            Season = Int(root, "season"),
            Episode = Int(root, "episode"),
        };
        if (Int(root, "runtime") is > 0 and var minutes)
            record.Runtime = TimeSpan.FromMinutes(minutes);
        record.Year ??= record.ReleaseDate?.Year;
        record.Rating = Rating(root);

        record.Genres.AddRange(Distinct(root.Elements("genre").SelectMany(e => e.Value.Split(" / ")).Select(Clean)));
        record.Tags.AddRange(Distinct(root.Elements("tag").Select(e => Clean(e.Value))));
        if (root.Element("set") is { } set)
        {
            record.CollectionName = Clean(set.Element("name")?.Value ?? (set.HasElements ? null : set.Value));
            record.CollectionKey = Clean(set.Attribute("tmdbcolid")?.Value);
            record.CollectionProvider = record.CollectionKey is null ? null : TmdbIds.ProviderId;
        }

        var order = 0;
        foreach (var actor in root.Elements("actor"))
        {
            if (Clean(actor.Element("name")?.Value) is not { } name)
                continue;
            var position = int.TryParse(actor.Element("order")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var o) ? o : order;
            var personKey = Clean(actor.Element("tmdbid")?.Value);
            record.Credits.Add(new CreditRecord(name, CreditKind.Actor, Clean(actor.Element("role")?.Value), position, personKey,
                Provider: personKey is null ? null : TmdbIds.ProviderId));
            order++;
        }
        foreach (var director in Distinct(root.Elements("director").Select(e => Clean(e.Value))))
            record.Credits.Add(new CreditRecord(director, CreditKind.Director, null, order++));
        foreach (var writer in Distinct(root.Elements("credits").Select(e => Clean(e.Value))))
            record.Credits.Add(new CreditRecord(writer, CreditKind.Writer, null, order++));

        ReadIds(root, kind, record);
        ReadImages(root, kind, record);
        return record;
    }

    private static void ReadIds(XElement root, string kind, MetadataRecord record)
    {
        foreach (var id in root.Elements("uniqueid"))
        {
            var type = id.Attribute("type")?.Value.Trim().ToLowerInvariant();
            if (type is "tmdb" or "imdb" or "tvdb" && Clean(id.Value) is { } value)
                record.ExternalIds.TryAdd(type, value);
        }
        AddId(record, "tmdb", Text(root, "tmdbid"));
        AddId(record, "imdb", Text(root, "imdbid") ?? Text(root, "imdb_id"));
        AddId(record, "tvdb", Text(root, "tvdbid"));
        // Altform <id>: IMDb-IDs beginnen mit „tt“, bei Serien und Episoden ist es sonst die TVDB-ID.
        if (Text(root, "id") is { } legacy)
        {
            if (legacy.StartsWith("tt", StringComparison.Ordinal))
                AddId(record, "imdb", legacy);
            else if (kind is "tvshow" or "episodedetails")
                AddId(record, "tvdb", legacy);
        }
    }

    private static void AddId(MetadataRecord record, string provider, string? value)
    {
        if (value is not null)
            record.ExternalIds.TryAdd(provider, value);
    }

    private static void ReadImages(XElement root, string kind, MetadataRecord record)
    {
        foreach (var thumb in root.Elements("thumb"))
        {
            var aspect = thumb.Attribute("aspect")?.Value.Trim().ToLowerInvariant();
            ImageKind? target = aspect switch
            {
                "poster" => ImageKind.Poster,
                "landscape" or "fanart" => ImageKind.Backdrop,
                "clearlogo" or "logo" => ImageKind.Logo,
                null or "" => kind == "episodedetails" ? ImageKind.Thumb : ImageKind.Poster,
                _ => null,
            };
            if (target is { } k && Url(thumb.Value) is { } url)
                record.Images.Add(new ImageCandidate(k, url));
        }
        foreach (var fanart in root.Elements("fanart").SelectMany(f => f.Elements("thumb")))
        {
            if (Url(fanart.Value) is { } url)
                record.Images.Add(new ImageCandidate(ImageKind.Backdrop, url));
        }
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
