using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Libraries;

namespace Snugshelf.LibraryTypes.Video;

/// <summary>
/// YouTube libraries (D155 (i), D164): no folders and no items; each user sees the subscriptions, new videos and
/// playlists of the own linked YouTube account, read live. Never scanned, refreshed or part of hubs, search, deletion
/// rules or import.
/// </summary>
public sealed class YouTubeType : ILibraryType
{
    public string Name => LibraryTypeNames.YouTube;

    public IReadOnlyList<KindDescriptor> Kinds => [];

    public bool HasFolders => false;

    public bool HasItems => false;

    public ParsedPath? ParsePath(string relativePath) => null;

    public SettingsImpact LibrarySettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

    public SettingsImpact ItemSettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

    public SettingsProblem? ValidateLibrarySettings(JsonObject settings) => VideoSettings.Validate(Name, settings);

    public SettingsProblem? ValidateItemSettings(string kind, JsonObject settings) => null;
}
