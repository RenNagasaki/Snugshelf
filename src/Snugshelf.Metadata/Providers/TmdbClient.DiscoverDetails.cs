using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;

namespace Snugshelf.Metadata.Providers;

/// <summary>An image of a TMDB title (<see cref="Path"/> checked by <see cref="TmdbClient.IsImagePath"/>), size of the original.</summary>
public sealed record TmdbImage(string Path, int? Width, int? Height);

/// <summary>A YouTube video of a TMDB title: <see cref="Key"/> is the YouTube id, <see cref="Type"/> <c>Trailer</c> or <c>Teaser</c>.</summary>
public sealed record TmdbVideo(string Key, string? Name, string Type, string? Language);

/// <summary>A person in the cast or crew of a TMDB title; <see cref="Role"/> is the character or the joined jobs.</summary>
public sealed record TmdbCredit(string TmdbId, string Name, CreditKind Kind, string? Role, string? ProfilePath);

/// <summary>
/// A TMDB title for the Discover detail page: texts in the target language with the English fallback (D120),
/// <see cref="Certification"/> raw for the requested country, <see cref="Rating"/> 0 to 100 like <c>Item.Rating</c>.
/// </summary>
public sealed record TmdbTitleDetails(
    DiscoverKind Kind, string TmdbId, string Title, string? OriginalTitle, int? Year, string? Tagline, string? Overview, IReadOnlyList<string> Genres,
    int? RuntimeMinutes, string? Certification, int? Rating, int VoteCount, bool Adult, string? PosterPath, string? BackdropPath,
    IReadOnlyList<TmdbImage> Backdrops, IReadOnlyList<TmdbImage> Posters, IReadOnlyList<TmdbVideo> Videos, IReadOnlyList<TmdbCredit> Cast,
    IReadOnlyList<TmdbCredit> Crew);

public sealed partial class TmdbClient
{
    public const int MaxDetailBackdrops = 20;
    public const int MaxDetailPosters = 10;
    public const int MaxDetailVideos = 10;
    public const int MaxDetailCast = 20;
    public const int MaxDetailCrew = 10;

    /// <summary>
    /// A movie or show for the Discover detail page in one call: images, videos, credits (shows: <c>aggregate_credits</c>), release
    /// dates or content ratings and, on a non-English server, translations. Images and videos in the base language, without
    /// language and English. <paramref name="ratingCountry"/> picks the certification. <c>null</c> on 404 or without a title.
    /// </summary>
    public async Task<TmdbTitleDetails?> GetTitleDetailsAsync(
        DiscoverKind kind, string tmdbId, string language, string ratingCountry, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tmdbId);
        ArgumentNullException.ThrowIfNull(language);
        var isShow = kind == DiscoverKind.Show;
        var english = MetadataLanguages.IsEnglish(language);
        var append = (isShow ? "images,videos,aggregate_credits,content_ratings" : "images,videos,credits,release_dates") + (english ? "" : ",translations");
        var languages = english ? "en,null" : $"{MetadataLanguages.Base(language)},null,en";
        var json = await GetAsync(
            $"{(isShow ? "tv" : "movie")}/{Uri.EscapeDataString(tmdbId)}?language={language}&append_to_response={append}"
            + $"&include_image_language={languages}&include_video_language={languages}", cancellationToken).ConfigureAwait(false);
        return json is null ? null : ParseTitleDetails(kind, tmdbId, json, language, ratingCountry);
    }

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
            isShow ? ShowCrew(json["created_by"] as JsonArray, json["aggregate_credits"]?["crew"] as JsonArray) : MovieCrew(json["credits"]?["crew"] as JsonArray));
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
            .OrderByDescending(v => v["official"] is JsonValue official && official.GetValueKind() == JsonValueKind.True)
            .ThenByDescending(v => DateTimeOffset.TryParse(Str(v, "published_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
                ? at
                : DateTimeOffset.MinValue)
            .Select(v => new TmdbVideo(Str(v, "key")!, Str(v, "name"), Str(v, "type")!, Str(v, "iso_639_1")))
            .DistinctBy(v => v.Key, StringComparer.Ordinal)
            .Take(MaxDetailVideos)];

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
