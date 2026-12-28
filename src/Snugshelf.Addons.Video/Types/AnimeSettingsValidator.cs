using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;

namespace Snugshelf.Addons.Video;

/// <summary>The setting "Anime" (D155 (j)) of movie and show libraries: true, false or null; nothing filters by it.</summary>
internal sealed class AnimeSettingsValidator
{
    public const string Key = "Anime";

    public SettingsProblem? ValidateLibrarySettings(string libraryType, JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings[Key] is not { } value)
            return null;
        if (libraryType != VideoTypeNames.Movies && libraryType != VideoTypeNames.Shows)
            return new SettingsProblem(VideoSettings.Invalid, Key, "Anime is a setting of movie and show libraries.");
        return value is JsonValue flag && flag.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            ? null
            : new SettingsProblem(VideoSettings.Invalid, Key, $"Anime '{value.ToJsonString()}' is not true or false.");
    }
}
