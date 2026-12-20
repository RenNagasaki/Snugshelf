using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;

namespace Snugshelf.LibraryTypes.Video;

/// <summary>
/// The library setting "Anime" (D155 (j)): a content switch of movie and show libraries, <c>true</c> or <c>false</c>
/// (<c>null</c> counts as absent). It only adds the Discover list "Aktuelle Season" to the library's Stoebern tab and the
/// daily anime mapping; nothing filters by it. Every video type asks it from its own settings validation.
/// </summary>
public sealed class AnimeSettingsValidator
{
    public const string Key = "Anime";

    public SettingsProblem? ValidateLibrarySettings(string libraryType, JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings[Key] is not { } value)
            return null;
        if (libraryType != LibraryTypeNames.Movies && libraryType != LibraryTypeNames.Shows)
            return new SettingsProblem(ItemErrors.SettingInvalid, detail: "Anime is a setting of movie and show libraries.");
        return value is JsonValue flag && flag.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            ? null
            : new SettingsProblem(ItemErrors.SettingInvalid, detail: $"Anime '{value.ToJsonString()}' is not true or false.");
    }
}
