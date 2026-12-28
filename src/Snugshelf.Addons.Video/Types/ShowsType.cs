using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;

namespace Snugshelf.Addons.Video;

/// <summary>A changed <c>EpisodeOrdering</c> needs a refresh, <c>FileNumbering</c> only a rematch (D48).</summary>
internal sealed class ShowsType : ILibraryType
{
    public const string EpisodeOrdering = "EpisodeOrdering";
    public const string FileNumbering = "FileNumbering";

    /// <summary>1 when the episode number is an absolute number (anime without a season).</summary>
    public const string AbsoluteNumbering = "AbsoluteNumbering";

    public string Name => VideoTypeNames.Shows;

    public IReadOnlyList<KindDescriptor> Kinds { get; } = [VideoKindDescriptors.Show, VideoKindDescriptors.Season, VideoKindDescriptors.Episode];

    public IReadOnlyList<string> DefaultMetadataProviders => VideoMetadataProviders.Default;

    public bool HasFolders => true;

    public bool HasItems => true;

    public ParsedPath? ParsePath(string relativePath) => ShowPathParser.Parse(relativePath);

    public SettingsImpact LibrarySettingsImpact(JsonObject? oldSettings, JsonObject? newSettings)
    {
        if (Changed(oldSettings, newSettings, EpisodeOrdering))
            return SettingsImpact.RefreshThenRematch;
        return Changed(oldSettings, newSettings, FileNumbering) ? SettingsImpact.Rematch : SettingsImpact.None;
    }

    public SettingsImpact ItemSettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) =>
        Changed(oldSettings, newSettings, EpisodeOrdering) ? SettingsImpact.RefreshThenRematch : SettingsImpact.None;

    public SettingsProblem? ValidateLibrarySettings(JsonObject settings) => VideoSettings.Validate(Name, settings);

    public SettingsProblem? ValidateItemSettings(string kind, JsonObject settings) => null;

    private static bool Changed(JsonObject? before, JsonObject? after, string key) =>
        !JsonNode.DeepEquals(before?[key], after?[key]);
}
