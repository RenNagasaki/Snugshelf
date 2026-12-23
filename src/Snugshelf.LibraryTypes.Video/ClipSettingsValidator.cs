using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Data.LiveTv;

namespace Snugshelf.LibraryTypes.Video;

/// <summary>
/// Settings of clips libraries: only <c>DefaultAgeRating</c> (an age stage or null); no metadata language. Every video
/// type asks it from its own settings validation.
/// </summary>
public sealed class ClipSettingsValidator
{
    // Same key as LibrarySettingKeys.Language in Snugshelf.Metadata, which this project cannot reference.
    private const string LanguageKey = "Language";

    public SettingsProblem? ValidateLibrarySettings(string libraryType, JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var isClips = libraryType == LibraryTypeNames.Clips;
        if (settings.TryGetPropertyValue(ClipRules.DefaultAgeRatingKey, out var rating))
        {
            if (!isClips)
                return new SettingsProblem(ItemErrors.SettingInvalid, ClipRules.DefaultAgeRatingKey, "DefaultAgeRating is a setting of clips libraries.");
            if (rating is not null && ClipRules.DefaultAgeRating(settings) is null)
                return new SettingsProblem(ItemErrors.SettingInvalid, ClipRules.DefaultAgeRatingKey, $"DefaultAgeRating '{rating.ToJsonString()}' is not one of 0, 6, 12, 16, 18.");
        }
        if (isClips && settings[LanguageKey] is not null)
            return new SettingsProblem(ItemErrors.SettingInvalid, LanguageKey, "Language is not a setting of clips libraries.");
        return null;
    }
}
