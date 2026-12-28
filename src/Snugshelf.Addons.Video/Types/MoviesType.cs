using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;

namespace Snugshelf.Addons.Video;

internal sealed class MoviesType : ILibraryType
{
    public string Name => VideoTypeNames.Movies;

    public IReadOnlyList<KindDescriptor> Kinds { get; } = [VideoKindDescriptors.Movie];

    public IReadOnlyList<string> DefaultMetadataProviders => VideoMetadataProviders.Default;

    public bool HasFolders => true;

    public bool HasItems => true;

    public ParsedPath? ParsePath(string relativePath) => MoviePathParser.Parse(relativePath);

    public SettingsImpact LibrarySettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

    public SettingsImpact ItemSettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

    public SettingsProblem? ValidateLibrarySettings(JsonObject settings) => VideoSettings.Validate(Name, settings);

    public SettingsProblem? ValidateItemSettings(string kind, JsonObject settings) => null;
}
