using System.Text.Json.Nodes;

namespace Snugshelf.Metadata.Anime;

/// <summary>An AniList season (<c>WINTER</c>, <c>SPRING</c>, <c>SUMMER</c>, <c>FALL</c>) with its year.</summary>
public sealed record AnimeSeason(string Season, int Year);

/// <summary>Season rules of the anime current season (D155 (j)).</summary>
public static class AnimeSeasons
{
    /// <summary>December belongs to WINTER of the next year; January and February WINTER, then three months per season.</summary>
    public static AnimeSeason Current(DateOnly today) => today.Month switch
    {
        12 => new AnimeSeason("WINTER", today.Year + 1),
        1 or 2 => new AnimeSeason("WINTER", today.Year),
        3 or 4 or 5 => new AnimeSeason("SPRING", today.Year),
        6 or 7 or 8 => new AnimeSeason("SUMMER", today.Year),
        _ => new AnimeSeason("FALL", today.Year),
    };
}

/// <summary>
/// The library setting "Anime" (D155 (j)): a content switch of movie and show libraries in <c>Library.Settings</c>, checked by
/// <c>AnimeSettingsValidator</c> of the addon <c>snugshelf.video</c>; never filtered in SQL.
/// </summary>
public static class AnimeLibrarySetting
{
    // Same key as AnimeSettingsValidator.Key in Snugshelf.Addons.Video, which this project cannot reference.
    public const string Key = "Anime";

    /// <summary><c>true</c> only for a stored JSON <c>true</c>.</summary>
    public static bool IsOn(string? settingsJson) =>
        LibrarySettingKeys.Parse(settingsJson)?[Key] is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.True;
}
