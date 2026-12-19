using System.Text.Json;
using System.Text.Json.Serialization;
using Snugshelf.Core.Paths;

namespace Snugshelf.Core.Integrations;

/// <summary>The *arr product of a service (<c>ExternalService.Kind</c> <c>sonarr</c> or <c>radarr</c>).</summary>
public enum ArrKind
{
    Sonarr,
    Radarr,
}

/// <summary>Radarr <c>minimumAvailability</c> values a target may send.</summary>
public enum ArrMinimumAvailability
{
    Announced,
    InCinemas,
    Released,
}

/// <summary>Sonarr <c>seriesType</c> values.</summary>
public enum ArrSeriesType
{
    Standard,
    Daily,
    Anime,
}

/// <summary>What an *arr unmonitor duty covers (<c>ExternalPendingAction.ActionKind</c> through <see cref="ArrActionKinds"/>).</summary>
public enum ArrUnmonitorKind
{
    Movie,
    Episode,
    Season,
    Series,
}

/// <summary>The stored <c>ExternalPendingAction.ActionKind</c> of each <see cref="ArrUnmonitorKind"/>.</summary>
public static class ArrActionKinds
{
    public const string UnmonitorMovie = "unmonitor-movie";

    public const string UnmonitorEpisode = "unmonitor-episode";

    public const string UnmonitorSeason = "unmonitor-season";

    public const string UnmonitorSeries = "unmonitor-series";

    public static IReadOnlyList<string> All { get; } = [UnmonitorMovie, UnmonitorEpisode, UnmonitorSeason, UnmonitorSeries];

    public static string Of(ArrUnmonitorKind kind) => kind switch
    {
        ArrUnmonitorKind.Movie => UnmonitorMovie,
        ArrUnmonitorKind.Episode => UnmonitorEpisode,
        ArrUnmonitorKind.Season => UnmonitorSeason,
        ArrUnmonitorKind.Series => UnmonitorSeries,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>
    /// The cleanup audit <c>Detail.kind</c> and notice text of an action kind: the <see cref="ArrUnmonitorKind"/> name
    /// written before the neutral tables (<c>Episode</c>), any other action kind as stored.
    /// </summary>
    public static string DetailName(string actionKind) => TryParse(actionKind, out var kind) ? kind.ToString() : actionKind;

    /// <summary><c>false</c> for an action kind that is not an *arr unmonitor.</summary>
    public static bool TryParse(string? actionKind, out ArrUnmonitorKind kind)
    {
        (var ok, kind) = actionKind switch
        {
            UnmonitorMovie => (true, ArrUnmonitorKind.Movie),
            UnmonitorEpisode => (true, ArrUnmonitorKind.Episode),
            UnmonitorSeason => (true, ArrUnmonitorKind.Season),
            UnmonitorSeries => (true, ArrUnmonitorKind.Series),
            _ => (false, default(ArrUnmonitorKind)),
        };
        return ok;
    }
}

/// <summary>
/// The one serializer of the *arr settings JSON columns (<c>ExternalService.Settings</c>,
/// <c>ExternalServiceTarget.Settings</c>, <c>MediaRequest.TargetSettings</c>, <c>ExternalPendingAction.Payload</c>):
/// camelCase keys, camelCase enum strings, nulls omitted. Only the records below read and write these columns.
/// </summary>
public static class ArrSettingsJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    public static string Write<T>(T value) where T : class
    {
        ArgumentNullException.ThrowIfNull(value);
        return JsonSerializer.Serialize(value, Options);
    }

    /// <summary>Unreadable or empty JSON gives <c>null</c>; the caller decides what that means.</summary>
    public static T? Parse<T>(string? json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Equal as parsed values: key order, whitespace and unknown keys do not count. Change detection uses this, never
    /// the stored text.
    /// </summary>
    public static bool ValueEquals<T>(T? a, T? b) where T : class =>
        a is null || b is null ? a is null && b is null : string.Equals(Write(a), Write(b), StringComparison.Ordinal);

    public static bool ValueEquals<T>(string? a, string? b) where T : class => ValueEquals(Parse<T>(a), Parse<T>(b));
}

/// <summary>Settings of a Sonarr or Radarr service (<c>ExternalService.Settings</c>).</summary>
public sealed record ArrServiceSettings
{
    /// <summary>The full list (<c>From</c> = *arr path, <c>To</c> = Snugshelf path), never filtered by.</summary>
    public IReadOnlyList<PathMapping> PathMappings { get; init; } = [];

    public bool RemoveEntryAfterDelete { get; init; }

    public string Write() => ArrSettingsJson.Write(this);

    public static ArrServiceSettings? Parse(string? json) => ArrSettingsJson.Parse<ArrServiceSettings>(json);
}

/// <summary>
/// Settings of a request target (<c>ExternalServiceTarget.Settings</c>): what a request sends to the *arr service
/// (D145, D146). Radarr uses <see cref="MinimumAvailability"/>; Sonarr the series type, season folders and anime fields.
/// </summary>
public sealed record ArrTargetSettings
{
    public const int MaxRootFolderLength = 2048;

    public int QualityProfileId { get; init; }

    public string RootFolderPath { get; init; } = "";

    public IReadOnlyList<int> Tags { get; init; } = [];

    /// <summary>Radarr only, <c>null</c> for Sonarr.</summary>
    public ArrMinimumAvailability? MinimumAvailability { get; init; }

    /// <summary>Sonarr only, <c>null</c> for Radarr.</summary>
    public ArrSeriesType? SeriesType { get; init; }

    /// <summary>Sonarr only, <c>null</c> for Radarr.</summary>
    public bool? SeasonFolders { get; init; }

    /// <summary>Sonarr only: profile for anime series, <c>null</c> = <see cref="QualityProfileId"/>.</summary>
    public int? AnimeQualityProfileId { get; init; }

    /// <summary>Sonarr only: root folder for anime series, <c>null</c> = <see cref="RootFolderPath"/>.</summary>
    public string? AnimeRootFolderPath { get; init; }

    /// <summary>Sonarr only: tags for anime series.</summary>
    public IReadOnlyList<int> AnimeTags { get; init; } = [];

    public bool SearchOnAdd { get; init; } = true;

    /// <summary>Adds the requesting user's tag to the *arr entry (D146, <c>RequestTagLabel</c>).</summary>
    public bool TagRequestsWithUser { get; init; }

    public string Write() => ArrSettingsJson.Write(this);

    public static ArrTargetSettings? Parse(string? json) => ArrSettingsJson.Parse<ArrTargetSettings>(json);
}

/// <summary>A request's overrides of its target (<c>MediaRequest.TargetSettings</c>); each <c>null</c> = the target's value.</summary>
public sealed record ArrRequestOverrides
{
    public int? QualityProfileId { get; init; }

    public string? RootFolderPath { get; init; }

    public IReadOnlyList<int>? Tags { get; init; }

    [JsonIgnore]
    public bool IsEmpty => QualityProfileId is null && RootFolderPath is null && Tags is null;

    public string Write() => ArrSettingsJson.Write(this);

    public static ArrRequestOverrides? Parse(string? json) => ArrSettingsJson.Parse<ArrRequestOverrides>(json);

    /// <summary>The column value: <c>null</c> when there is no override.</summary>
    public static string? ToColumn(ArrRequestOverrides? overrides) => overrides is null || overrides.IsEmpty ? null : overrides.Write();
}

/// <summary>
/// *arr ids of an unmonitor duty (<c>ExternalPendingAction.Payload</c>, re-review R-M4): always the candidate's whole
/// scope, not only the files already deleted. <c>Movie</c>: <see cref="MovieId"/>. <c>Episode</c>: <see cref="SeriesId"/>
/// and <see cref="EpisodeIds"/>. <c>Season</c>: also <see cref="SeasonNumber"/> (season flag). <c>Series</c>:
/// <see cref="SeriesId"/>.
/// </summary>
public sealed record ArrUnmonitorIds(int? MovieId = null, int? SeriesId = null, int? SeasonNumber = null, IReadOnlyList<int>? EpisodeIds = null)
{
    public string Write() => ArrSettingsJson.Write(this);

    /// <summary>Unreadable JSON gives <c>null</c> (the duty then stays open and counts failed attempts).</summary>
    public static ArrUnmonitorIds? Parse(string? json) => ArrSettingsJson.Parse<ArrUnmonitorIds>(json);
}
