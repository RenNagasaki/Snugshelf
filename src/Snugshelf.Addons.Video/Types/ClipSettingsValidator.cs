using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;

namespace Snugshelf.Addons.Video;

/// <summary>The settings of clips libraries: <c>DefaultAgeRating</c> (an age stage or null) and no metadata language.</summary>
internal sealed class ClipSettingsValidator
{
    public const string DefaultAgeRatingKey = "DefaultAgeRating";

    private const string LanguageKey = "Language";

    public SettingsProblem? ValidateLibrarySettings(string libraryType, JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var isClips = libraryType == VideoTypeNames.Clips;
        if (settings.TryGetPropertyValue(DefaultAgeRatingKey, out var rating))
        {
            if (!isClips)
                return new SettingsProblem(VideoSettings.Invalid, DefaultAgeRatingKey, "DefaultAgeRating is a setting of clips libraries.");
            if (rating is not null && !IsAgeStage(rating))
                return new SettingsProblem(VideoSettings.Invalid, DefaultAgeRatingKey, $"DefaultAgeRating '{rating.ToJsonString()}' is not one of 0, 6, 12, 16, 18.");
        }
        if (isClips && settings[LanguageKey] is not null)
            return new SettingsProblem(VideoSettings.Invalid, LanguageKey, "Language is not a setting of clips libraries.");
        return null;
    }

    private static bool IsAgeStage(JsonNode rating) =>
        rating is JsonValue value
        && value.GetValueKind() == JsonValueKind.Number
        && int.TryParse(value.ToJsonString(), NumberStyles.None, CultureInfo.InvariantCulture, out var age)
        && age is 0 or 6 or 12 or 16 or 18;
}
