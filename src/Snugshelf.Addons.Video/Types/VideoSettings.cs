using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;

namespace Snugshelf.Addons.Video;

internal static class VideoSettings
{
    /// <summary>The host's own code: for first-party types it stays without the addon prefix and keeps the core text.</summary>
    public const string Invalid = "item.setting_invalid";

    private static readonly ClipSettingsValidator Clips = new();
    private static readonly AnimeSettingsValidator Anime = new();

    public static SettingsProblem? Validate(string libraryType, JsonObject settings) =>
        Clips.ValidateLibrarySettings(libraryType, settings) ?? Anime.ValidateLibrarySettings(libraryType, settings);
}
