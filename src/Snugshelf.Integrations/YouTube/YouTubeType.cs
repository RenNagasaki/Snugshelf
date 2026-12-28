using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Data.LiveTv;

namespace Snugshelf.Integrations.YouTube;

/// <summary>
/// YouTube libraries (D155 (i), D164): no folders and no items; each user sees the subscriptions, new videos and
/// playlists of the own linked YouTube account, read live. Never scanned, refreshed or part of hubs, search, deletion
/// rules or import. The settings of the video types (<c>DefaultAgeRating</c>, <c>Anime</c>) are refused.
/// </summary>
public sealed class YouTubeType : ILibraryType
{
    // Same key as AnimeLibrarySetting.Key in Snugshelf.Metadata, which this project cannot reference.
    private const string AnimeKey = "Anime";

    public string Name => LibraryTypeNames.YouTube;

    public IReadOnlyList<KindDescriptor> Kinds => [];

    public bool HasFolders => false;

    public bool HasItems => false;

    public ParsedPath? ParsePath(string relativePath) => null;

    public SettingsImpact LibrarySettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

    public SettingsImpact ItemSettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

    public SettingsProblem? ValidateLibrarySettings(JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.ContainsKey(ClipRules.DefaultAgeRatingKey))
            return new SettingsProblem(ItemErrors.SettingInvalid, ClipRules.DefaultAgeRatingKey, "DefaultAgeRating is a setting of clips libraries.");
        return settings[AnimeKey] is null
            ? null
            : new SettingsProblem(ItemErrors.SettingInvalid, AnimeKey, "Anime is a setting of movie and show libraries.");
    }

    public SettingsProblem? ValidateItemSettings(string kind, JsonObject settings) => null;
}
