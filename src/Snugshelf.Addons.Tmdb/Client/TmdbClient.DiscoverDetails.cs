using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Snugshelf.Addons.Abstractions.Metadata;

namespace Snugshelf.Addons.Tmdb;

/// <summary>An image of a TMDB title (<see cref="Path"/> checked by <see cref="TmdbImages.IsImagePath"/>), size of the original.</summary>
internal sealed record TmdbImage(string Path, int? Width, int? Height);

/// <summary>
/// A YouTube video of a TMDB title: <see cref="Key"/> is the YouTube id, <see cref="Type"/> <c>Trailer</c> or <c>Teaser</c>,
/// <see cref="Language"/> the ISO 639-1 code (<c>null</c> without language).
/// </summary>
internal sealed record TmdbVideo(string Key, string? Name, string Type, string? Language, bool Official = false, DateTimeOffset? PublishedAt = null);

/// <summary>A person in the cast or crew of a TMDB title; <see cref="Role"/> is the character or the joined jobs.</summary>
internal sealed record TmdbCredit(string TmdbId, string Name, string Kind, string? Role, string? ProfilePath);

/// <summary>
/// A TMDB title for the Discover detail page: texts in the target language with the English fallback (D120),
/// <see cref="Certification"/> raw for the requested country, <see cref="Rating"/> 0 to 100 like <c>Item.Rating</c>.
/// <see cref="Videos"/> are the YouTube trailers and teasers in the requested languages, unranked (the host ranks them per
/// viewer), <see cref="OriginalLanguage"/> ISO 639-1.
/// </summary>
internal sealed record TmdbTitleDetails(
    string ContentKind, string TmdbId, string Title, string? OriginalTitle, int? Year, string? Tagline, string? Overview, IReadOnlyList<string> Genres,
    int? RuntimeMinutes, string? Certification, int? Rating, int VoteCount, bool Adult, string? PosterPath, string? BackdropPath,
    IReadOnlyList<TmdbImage> Backdrops, IReadOnlyList<TmdbImage> Posters, IReadOnlyList<TmdbVideo> Videos, IReadOnlyList<TmdbCredit> Cast,
    IReadOnlyList<TmdbCredit> Crew, string? OriginalLanguage = null);

internal sealed partial class TmdbClient
{
    public const int MaxDetailBackdrops = 20;
    public const int MaxDetailPosters = 10;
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
        string contentKind, string tmdbId, string language, string ratingCountry, IReadOnlyCollection<string> videoLanguages, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tmdbId);
        ArgumentNullException.ThrowIfNull(language);
        ArgumentNullException.ThrowIfNull(videoLanguages);
        var isShow = IsShow(contentKind);
        var path = $"{MediaOf(contentKind)}/{Uri.EscapeDataString(tmdbId)}";
        var english = TmdbLanguages.IsEnglish(language);
        var append = (isShow ? "images,videos,aggregate_credits,content_ratings" : "images,videos,credits,release_dates") + (english ? "" : ",translations");
        var imageLanguages = english ? "en,null" : $"{TmdbLanguages.Base(language)},null,en";
        var requested = VideoLanguageSet(videoLanguages);
        var videoFilter = requested.Count == 0 ? "null" : $"{string.Join(',', requested)},null";
        var json = await GetAsync(
            $"{path}?language={language}&append_to_response={append}"
            + $"&include_image_language={imageLanguages}&include_video_language={videoFilter}", cancellationToken).ConfigureAwait(false);
        if (json is null)
            return null;
        var extra = Str(json, "original_language") is { } original && IsLanguageCode(original) && !requested.Contains(original, StringComparer.Ordinal)
            ? await GetAsync($"{path}/videos?include_video_language={original}", cancellationToken).ConfigureAwait(false)
            : null;
        return ParseTitleDetails(contentKind, tmdbId, json, Objects(extra, "results"), language, ratingCountry);
    }

    /// <summary>The sorted, distinct ISO 639-1 codes TMDB filters videos by.</summary>
    public static IReadOnlyList<string> VideoLanguageSet(IEnumerable<string> languages)
    {
        ArgumentNullException.ThrowIfNull(languages);
        return [.. languages.Where(IsLanguageCode).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    private static bool IsLanguageCode(string value) => value.Length == 2 && value.All(char.IsAsciiLetterLower);

    private static TmdbTitleDetails? ParseTitleDetails(
        string contentKind, string tmdbId, JsonObject json, IEnumerable<JsonObject> extraVideos, string language, string ratingCountry)
    {
        var isShow = IsShow(contentKind);
        var nameField = isShow ? "name" : "title";
        var original = Str(json, isShow ? "original_name" : "original_title");
        var text = LocalizedText.Of(json, language);
        if (text.Get(nameField, original) is not { } title)
            return null;
        var credits = Child(json, isShow ? "aggregate_credits" : "credits");
        var images = Child(json, "images");
        var poster = TmdbLanguages.IsEnglish(language) ? null : PosterFor(json, language);
        return new TmdbTitleDetails(
            contentKind, tmdbId, title, original,
            DateYear(Str(json, isShow ? "first_air_date" : "release_date")),
            text.Get("tagline", Str(json, "tagline")),
            text.Get("overview", Str(json, "overview")),
            [.. Objects(json, "genres").Select(g => Str(g, "name")).OfType<string>()],
            Positive(isShow ? Array(json, "episode_run_time").FirstOrDefault() : json["runtime"]),
            isShow ? ShowCertification(json, ratingCountry) : MovieCertification(json, ratingCountry),
            Rating(json),
            Math.Max(0, IntOf(json["vote_count"]) ?? 0),
            IsTrue(json["adult"]),
            (poster ?? Str(json, "poster_path")) is { } path && TmdbImages.IsImagePath(path) ? path : null,
            ImagePath(json, "backdrop_path"),
            DetailImages(Objects(images, "backdrops"), i => Str(i, "iso_639_1") is null ? 0 : 1, MaxDetailBackdrops),
            DetailImages(Objects(images, "posters"), i => LanguageRank(Str(i, "iso_639_1"), language), MaxDetailPosters),
            Videos(Objects(Child(json, "videos"), "results").Concat(extraVideos)),
            isShow ? ShowCast(Objects(credits, "cast")) : MovieCast(Objects(credits, "cast")),
            isShow ? ShowCrew(Objects(json, "created_by"), Objects(credits, "crew")) : MovieCrew(Objects(credits, "crew")),
            Str(json, "original_language") is { } originalLanguage && IsLanguageCode(originalLanguage) ? originalLanguage : null);
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{6,20}$")]
    private static partial Regex YouTubeKey();

    private static int LanguageRank(string? imageLanguage, string language) =>
        imageLanguage == TmdbLanguages.Base(language) ? 0 : imageLanguage == "en" ? 1 : imageLanguage is null ? 2 : 3;

    private static List<TmdbImage> DetailImages(IEnumerable<JsonObject> list, Func<JsonObject, int> rank, int limit) =>
        [.. list
            .Where(i => TmdbImages.IsImagePath(Str(i, "file_path")))
            .Select((i, index) => (Json: i, Index: index))
            .OrderBy(i => rank(i.Json)).ThenBy(i => i.Index)
            .Select(i => new TmdbImage(Str(i.Json, "file_path")!, IntOf(i.Json["width"]), IntOf(i.Json["height"])))
            .DistinctBy(i => i.Path, StringComparer.Ordinal)
            .Take(limit)];

    private static List<TmdbVideo> Videos(IEnumerable<JsonObject> list) =>
        [.. list
            .Where(v => Str(v, "site") == "YouTube" && Str(v, "type") is "Trailer" or "Teaser" && Str(v, "key") is { } key && YouTubeKey().IsMatch(key))
            .Select(v => new TmdbVideo(
                Str(v, "key")!, Str(v, "name"), Str(v, "type")!, Str(v, "iso_639_1"),
                IsTrue(v["official"]),
                DateTimeOffset.TryParse(Str(v, "published_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null))
            .DistinctBy(v => v.Key, StringComparer.Ordinal)
            .Take(MaxDetailVideoCandidates)];

    private static List<TmdbCredit> MovieCast(IEnumerable<JsonObject> list) => Cast(list, c => Str(c, "character"));

    private static List<TmdbCredit> ShowCast(IEnumerable<JsonObject> list) => Cast(list, c =>
    {
        var characters = Objects(c, "roles")
            .Select((r, i) => (Json: r, Index: i))
            .OrderByDescending(r => IntOf(r.Json["episode_count"]) ?? 0).ThenBy(r => r.Index)
            .Select(r => Str(r.Json, "character")).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        return characters.Count == 0 ? null : string.Join(" / ", characters);
    });

    private static List<TmdbCredit> Cast(IEnumerable<JsonObject> list, Func<JsonObject, string?> role) =>
        [.. list
            .Select((c, i) => (Json: c, Index: i))
            .OrderBy(c => IntOf(c.Json["order"]) ?? int.MaxValue).ThenBy(c => c.Index)
            .Where(c => NumericId(c.Json) is not null && Str(c.Json, "name") is not null)
            .Select(c => new TmdbCredit(NumericId(c.Json)!, Str(c.Json, "name")!, MetadataCreditKinds.Actor, role(c.Json), ImagePath(c.Json, "profile_path")))
            .DistinctBy(c => c.TmdbId, StringComparer.Ordinal)
            .Take(MaxDetailCast)];

    private static string? CrewKind(string? job) => job switch
    {
        "Director" => MetadataCreditKinds.Director,
        "Screenplay" or "Writer" => MetadataCreditKinds.Writer,
        _ => null,
    };

    /// <summary>Directors, then writers, in TMDB order; one entry per person with the jobs joined.</summary>
    private static List<TmdbCredit> MovieCrew(IEnumerable<JsonObject> list)
    {
        var jobs = list
            .Select(c => (Json: c, Kind: CrewKind(Str(c, "job"))))
            .Where(c => c.Kind is not null)
            .OrderBy(c => c.Kind == MetadataCreditKinds.Director ? 0 : 1)
            .Select(c => (c.Json, c.Kind!, Str(c.Json, "job")!));
        return JoinCrew(jobs);
    }

    /// <summary>
    /// <c>created_by</c> as writers with the role <c>Creator</c> first, then directors and writers of <c>aggregate_credits</c> by
    /// <c>total_episode_count</c>; one entry per person with the jobs joined.
    /// </summary>
    private static List<TmdbCredit> ShowCrew(IEnumerable<JsonObject> creators, IEnumerable<JsonObject> crew)
    {
        var created = creators.Select(c => (c, MetadataCreditKinds.Writer, "Creator"));
        var episodes = crew
            .Select((c, i) => (Json: c, Index: i))
            .OrderByDescending(c => IntOf(c.Json["total_episode_count"]) ?? 0).ThenBy(c => c.Index)
            .SelectMany(c => Objects(c.Json, "jobs")
                .Select(j => Str(j, "job"))
                .Where(job => CrewKind(job) is not null)
                .OrderBy(job => CrewKind(job) == MetadataCreditKinds.Director ? 0 : 1)
                .Select(job => (c.Json, CrewKind(job)!, job!)));
        return JoinCrew(created.Concat(episodes));
    }

    private static List<TmdbCredit> JoinCrew(IEnumerable<(JsonObject Json, string Kind, string Job)> jobs)
    {
        var order = new List<string>();
        var people = new Dictionary<string, (TmdbCredit Credit, List<string> Jobs)>(StringComparer.Ordinal);
        foreach (var (json, kind, job) in jobs)
        {
            if (NumericId(json) is not { } id || Str(json, "name") is not { } name)
                continue;
            if (!people.TryGetValue(id, out var entry))
            {
                if (order.Count == MaxDetailCrew)
                    continue;
                entry = (new TmdbCredit(id, name, kind, null, ImagePath(json, "profile_path")), []);
                people[id] = entry;
                order.Add(id);
            }
            if (!entry.Jobs.Contains(job, StringComparer.Ordinal))
                entry.Jobs.Add(job);
        }
        return [.. order.Select(id => people[id].Credit with { Role = string.Join(", ", people[id].Jobs) })];
    }
}
