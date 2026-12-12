using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Playback;

namespace Snugshelf.Metadata.Providers;

/// <summary>An image of a TMDB title (<see cref="Path"/> checked by <see cref="TmdbClient.IsImagePath"/>), size of the original.</summary>
public sealed record TmdbImage(string Path, int? Width, int? Height);

/// <summary>
/// A YouTube video of a TMDB title: <see cref="Key"/> is the YouTube id, <see cref="Type"/> <c>Trailer</c> or <c>Teaser</c>,
/// <see cref="Language"/> the ISO 639-1 code (<c>null</c> without language).
/// </summary>
public sealed record TmdbVideo(string Key, string? Name, string Type, string? Language, bool Official = false, DateTimeOffset? PublishedAt = null);

/// <summary>
/// The trailer languages of a viewer (D155 (3)): the audio language of the playback settings when it names a language, the
/// server language, English; the title's original language follows. Ranking: index in that list (no language last), then
/// official, then newest, at most <see cref="TmdbClient.MaxDetailVideos"/>.
/// </summary>
public static class TrailerLanguages
{
    /// <summary>ISO 639-1 codes, distinct, in preference order. <paramref name="audioLang"/> is ISO 639-2/B as stored in the prefs.</summary>
    public static IReadOnlyList<string> Of(string? audioLang, string serverLanguage)
    {
        ArgumentNullException.ThrowIfNull(serverLanguage);
        List<string> languages = [];
        if (PlaybackLanguages.ToBcp47(audioLang) is { } audio)
            languages.Add(audio);
        languages.Add(MetadataLanguages.Base(serverLanguage));
        languages.Add("en");
        return [.. languages.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The videos of a title in the order of <paramref name="languages"/>, the original language appended when missing.</summary>
    public static IReadOnlyList<TmdbVideo> Rank(TmdbTitleDetails details, IReadOnlyList<string> languages)
    {
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(languages);
        IReadOnlyList<string> order = details.OriginalLanguage is { } original && !languages.Contains(original, StringComparer.Ordinal)
            ? [.. languages, original]
            : languages;
        return Rank(details.Videos, order);
    }

    public static IReadOnlyList<TmdbVideo> Rank(IEnumerable<TmdbVideo> videos, IReadOnlyList<string> languages)
    {
        ArgumentNullException.ThrowIfNull(videos);
        ArgumentNullException.ThrowIfNull(languages);
        int LanguageRank(string? language)
        {
            if (language is null)
                return languages.Count + 1;
            for (var i = 0; i < languages.Count; i++)
            {
                if (string.Equals(languages[i], language, StringComparison.Ordinal))
                    return i;
            }
            return languages.Count;
        }
        return [.. videos
            .OrderBy(v => LanguageRank(v.Language))
            .ThenByDescending(v => v.Official)
            .ThenByDescending(v => v.PublishedAt ?? DateTimeOffset.MinValue)
            .Take(TmdbClient.MaxDetailVideos)];
    }
}

/// <summary>A person in the cast or crew of a TMDB title; <see cref="Role"/> is the character or the joined jobs.</summary>
public sealed record TmdbCredit(string TmdbId, string Name, CreditKind Kind, string? Role, string? ProfilePath);

/// <summary>
/// A TMDB title for the Discover detail page: texts in the target language with the English fallback (D120),
/// <see cref="Certification"/> raw for the requested country, <see cref="Rating"/> 0 to 100 like <c>Item.Rating</c>.
/// <see cref="Videos"/> are the YouTube trailers and teasers in the requested languages, unranked (ranked per viewer by
/// <see cref="TrailerLanguages"/>), <see cref="OriginalLanguage"/> ISO 639-1.
/// </summary>
public sealed record TmdbTitleDetails(
    DiscoverKind Kind, string TmdbId, string Title, string? OriginalTitle, int? Year, string? Tagline, string? Overview, IReadOnlyList<string> Genres,
    int? RuntimeMinutes, string? Certification, int? Rating, int VoteCount, bool Adult, string? PosterPath, string? BackdropPath,
    IReadOnlyList<TmdbImage> Backdrops, IReadOnlyList<TmdbImage> Posters, IReadOnlyList<TmdbVideo> Videos, IReadOnlyList<TmdbCredit> Cast,
    IReadOnlyList<TmdbCredit> Crew, string? OriginalLanguage = null);

public sealed partial class TmdbClient
{
    public const int MaxDetailBackdrops = 20;
    public const int MaxDetailPosters = 10;
    public const int MaxDetailVideos = 10;
    private const int MaxDetailVideoCandidates = 50;
    public const int MaxDetailCast = 20;
    public const int MaxDetailCrew = 10;

    /// <summary>
    /// A movie or show for the Discover detail page: images, videos, credits (shows: <c>aggregate_credits</c>), release dates or
    /// content ratings and, on a non-English server, translations in one call. Images in the base language, without language and
    /// English; videos in <paramref name="videoLanguages"/> (ISO 639-1) and without language, plus a second call for the videos
    /// in the original language when that is not among them. <paramref name="ratingCountry"/> picks the certification.
    /// <c>null</c> on 404 or without a title.
    /// </summary>
    public async Task<TmdbTitleDetails?> GetTitleDetailsAsync(
        DiscoverKind kind, string tmdbId, string language, string ratingCountry, IReadOnlyCollection<string> videoLanguages, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tmdbId);
        ArgumentNullException.ThrowIfNull(language);
        ArgumentNullException.ThrowIfNull(videoLanguages);
        var isShow = kind == DiscoverKind.Show;
        var path = $"{(isShow ? "tv" : "movie")}/{Uri.EscapeDataString(tmdbId)}";
        var english = MetadataLanguages.IsEnglish(language);
        var append = (isShow ? "images,videos,aggregate_credits,content_ratings" : "images,videos,credits,release_dates") + (english ? "" : ",translations");
        var imageLanguages = english ? "en,null" : $"{MetadataLanguages.Base(language)},null,en";
        var requested = VideoLanguageSet(videoLanguages);
        var videoFilter = requested.Count == 0 ? "null" : $"{string.Join(',', requested)},null";
        var json = await GetAsync(
            $"{path}?language={language}&append_to_response={append}"
            + $"&include_image_language={imageLanguages}&include_video_language={videoFilter}", cancellationToken).ConfigureAwait(false);
        if (json is null)
            return null;
        if (Str(json, "original_language") is { } original && IsLanguageCode(original) && !requested.Contains(original, StringComparer.Ordinal)
            && await GetAsync($"{path}/videos?include_video_language={original}", cancellationToken).ConfigureAwait(false) is { } extra
            && extra["results"] is JsonArray more)
        {
            if (json["videos"] is not JsonObject videos)
                json["videos"] = videos = new JsonObject();
            if (videos["results"] is not JsonArray results)
                videos["results"] = results = [];
            foreach (var video in more.ToList())
            {
                more.Remove(video);
                results.Add(video);
            }
        }
        return ParseTitleDetails(kind, tmdbId, json, language, ratingCountry);
    }

    /// <summary>The same call with the trailer languages of a viewer without an audio preference (<see cref="TrailerLanguages.Of"/>).</summary>
    public Task<TmdbTitleDetails?> GetTitleDetailsAsync(
        DiscoverKind kind, string tmdbId, string language, string ratingCountry, CancellationToken cancellationToken) =>
        GetTitleDetailsAsync(kind, tmdbId, language, ratingCountry, [.. TrailerLanguages.Of(null, language)], cancellationToken);

    /// <summary>The sorted, distinct ISO 639-1 codes TMDB filters videos by; the details cache keys on the same set.</summary>
    public static IReadOnlyList<string> VideoLanguageSet(IEnumerable<string> languages)
    {
        ArgumentNullException.ThrowIfNull(languages);
        return [.. languages.Where(IsLanguageCode).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    private static bool IsLanguageCode(string value) => value.Length == 2 && value.All(char.IsAsciiLetterLower);

    internal static TmdbTitleDetails? ParseTitleDetails(DiscoverKind kind, string tmdbId, JsonObject json, string language, string ratingCountry)
    {
        var isShow = kind == DiscoverKind.Show;
        var nameField = isShow ? "name" : "title";
        var original = Str(json, isShow ? "original_name" : "original_title");
        var text = LocalizedText.Of(json, language);
        if (text.Get(nameField, original) is not { } title)
            return null;
        var images = json["images"] as JsonObject;
        var poster = MetadataLanguages.IsEnglish(language) ? null : PosterFor(json, language);
        return new TmdbTitleDetails(
            kind, tmdbId, title, original,
            DateYear(Str(json, isShow ? "first_air_date" : "release_date")),
            text.Get("tagline", Str(json, "tagline")),
            text.Get("overview", Str(json, "overview")),
            [.. (json["genres"] as JsonArray ?? []).OfType<JsonObject>().Select(g => Str(g, "name")).OfType<string>()],
            Positive(isShow ? (json["episode_run_time"] as JsonArray)?.FirstOrDefault() : json["runtime"]),
            isShow ? ShowCertification(json, ratingCountry) : MovieCertification(json, ratingCountry),
            Rating(json),
            Math.Max(0, IntOf(json["vote_count"]) ?? 0),
            json["adult"] is JsonValue adult && adult.GetValueKind() == JsonValueKind.True,
            ImagePath(poster ?? Str(json, "poster_path")),
            ImagePath(Str(json, "backdrop_path")),
            DetailImages(images?["backdrops"] as JsonArray, i => Str(i, "iso_639_1") is null ? 0 : 1, MaxDetailBackdrops),
            DetailImages(images?["posters"] as JsonArray, i => LanguageRank(Str(i, "iso_639_1"), language), MaxDetailPosters),
            Videos(json["videos"]?["results"] as JsonArray),
            isShow ? ShowCast(json["aggregate_credits"]?["cast"] as JsonArray) : MovieCast(json["credits"]?["cast"] as JsonArray),
            isShow ? ShowCrew(json["created_by"] as JsonArray, json["aggregate_credits"]?["crew"] as JsonArray) : MovieCrew(json["credits"]?["crew"] as JsonArray),
            Str(json, "original_language") is { } originalLanguage && IsLanguageCode(originalLanguage) ? originalLanguage : null);
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{6,20}$")]
    private static partial Regex YouTubeKey();

    private static string? ImagePath(string? path) => IsImagePath(path) ? path : null;

    private static int? Positive(JsonNode? node) => IntOf(node) is > 0 and var value ? value : null;

    private static int LanguageRank(string? imageLanguage, string language) =>
        imageLanguage == MetadataLanguages.Base(language) ? 0 : imageLanguage == "en" ? 1 : imageLanguage is null ? 2 : 3;

    private static string? PersonId(JsonObject json) =>
        json["id"] is JsonValue id && id.GetValueKind() == JsonValueKind.Number && id.TryGetValue<long>(out var value) && value > 0
            ? value.ToString(CultureInfo.InvariantCulture)
            : null;

    private static List<TmdbImage> DetailImages(JsonArray? list, Func<JsonObject, int> rank, int limit) =>
        [.. (list ?? []).OfType<JsonObject>()
            .Where(i => IsImagePath(Str(i, "file_path")))
            .Select((i, index) => (Json: i, Index: index))
            .OrderBy(i => rank(i.Json)).ThenBy(i => i.Index)
            .Select(i => new TmdbImage(Str(i.Json, "file_path")!, IntOf(i.Json["width"]), IntOf(i.Json["height"])))
            .DistinctBy(i => i.Path, StringComparer.Ordinal)
            .Take(limit)];

    private static List<TmdbVideo> Videos(JsonArray? list) =>
        [.. (list ?? []).OfType<JsonObject>()
            .Where(v => Str(v, "site") == "YouTube" && Str(v, "type") is "Trailer" or "Teaser" && Str(v, "key") is { } key && YouTubeKey().IsMatch(key))
            .Select(v => new TmdbVideo(
                Str(v, "key")!, Str(v, "name"), Str(v, "type")!, Str(v, "iso_639_1"),
                v["official"] is JsonValue official && official.GetValueKind() == JsonValueKind.True,
                DateTimeOffset.TryParse(Str(v, "published_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null))
            .DistinctBy(v => v.Key, StringComparer.Ordinal)
            .Take(MaxDetailVideoCandidates)];

    private static List<TmdbCredit> MovieCast(JsonArray? list) => Cast(list, c => Str(c, "character"));

    private static List<TmdbCredit> ShowCast(JsonArray? list) => Cast(list, c =>
    {
        var characters = (c["roles"] as JsonArray ?? []).OfType<JsonObject>()
            .Select((r, i) => (Json: r, Index: i))
            .OrderByDescending(r => IntOf(r.Json["episode_count"]) ?? 0).ThenBy(r => r.Index)
            .Select(r => Str(r.Json, "character")).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        return characters.Count == 0 ? null : string.Join(" / ", characters);
    });

    private static List<TmdbCredit> Cast(JsonArray? list, Func<JsonObject, string?> role) =>
        [.. (list ?? []).OfType<JsonObject>()
            .Select((c, i) => (Json: c, Index: i))
            .OrderBy(c => IntOf(c.Json["order"]) ?? int.MaxValue).ThenBy(c => c.Index)
            .Where(c => PersonId(c.Json) is not null && Str(c.Json, "name") is not null)
            .Select(c => new TmdbCredit(PersonId(c.Json)!, Str(c.Json, "name")!, CreditKind.Actor, role(c.Json), ProfileOf(c.Json)))
            .DistinctBy(c => c.TmdbId, StringComparer.Ordinal)
            .Take(MaxDetailCast)];

    private static CreditKind? CrewKind(string? job) => job switch
    {
        "Director" => CreditKind.Director,
        "Screenplay" or "Writer" => CreditKind.Writer,
        _ => null,
    };

    /// <summary>Directors, then writers, in TMDB order; one entry per person with the jobs joined.</summary>
    private static List<TmdbCredit> MovieCrew(JsonArray? list)
    {
        var jobs = (list ?? []).OfType<JsonObject>()
            .Select(c => (Json: c, Kind: CrewKind(Str(c, "job"))))
            .Where(c => c.Kind is not null)
            .OrderBy(c => c.Kind == CreditKind.Director ? 0 : 1)
            .Select(c => (c.Json, c.Kind!.Value, Str(c.Json, "job")!));
        return JoinCrew(jobs);
    }

    /// <summary>
    /// <c>created_by</c> as writers with the role <c>Creator</c> first, then directors and writers of <c>aggregate_credits</c> by
    /// <c>total_episode_count</c>; one entry per person with the jobs joined.
    /// </summary>
    private static List<TmdbCredit> ShowCrew(JsonArray? creators, JsonArray? crew)
    {
        var created = (creators ?? []).OfType<JsonObject>().Select(c => (c, CreditKind.Writer, "Creator"));
        var episodes = (crew ?? []).OfType<JsonObject>()
            .Select((c, i) => (Json: c, Index: i))
            .OrderByDescending(c => IntOf(c.Json["total_episode_count"]) ?? 0).ThenBy(c => c.Index)
            .SelectMany(c => (c.Json["jobs"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(j => Str(j, "job"))
                .Where(job => CrewKind(job) is not null)
                .OrderBy(job => CrewKind(job) == CreditKind.Director ? 0 : 1)
                .Select(job => (c.Json, CrewKind(job)!.Value, job!)));
        return JoinCrew(created.Concat(episodes));
    }

    private static List<TmdbCredit> JoinCrew(IEnumerable<(JsonObject Json, CreditKind Kind, string Job)> jobs)
    {
        var order = new List<string>();
        var people = new Dictionary<string, (TmdbCredit Credit, List<string> Jobs)>(StringComparer.Ordinal);
        foreach (var (json, kind, job) in jobs)
        {
            if (PersonId(json) is not { } id || Str(json, "name") is not { } name)
                continue;
            if (!people.TryGetValue(id, out var entry))
            {
                if (order.Count == MaxDetailCrew)
                    continue;
                entry = (new TmdbCredit(id, name, kind, null, ProfileOf(json)), []);
                people[id] = entry;
                order.Add(id);
            }
            if (!entry.Jobs.Contains(job, StringComparer.Ordinal))
                entry.Jobs.Add(job);
        }
        return [.. order.Select(id => people[id].Credit with { Role = string.Join(", ", people[id].Jobs) })];
    }
}
