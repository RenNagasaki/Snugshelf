using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Libraries;

namespace Snugshelf.LibraryTypes.Video;

/// <summary>Clips libraries: no setting affects the identity of a clip.</summary>
public sealed class ClipsType : ILibraryType
{
    public string Name => LibraryTypeNames.Clips;

    public IReadOnlyList<KindDescriptor> Kinds { get; } = [VideoKindDescriptors.Clip];

    public bool HasFolders => true;

    public bool HasItems => true;

    public ParsedPath? ParsePath(string relativePath) => ClipPathParser.Parse(relativePath);

    public SettingsImpact LibrarySettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

    public SettingsImpact ItemSettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

    public SettingsProblem? ValidateLibrarySettings(JsonObject settings) => VideoSettings.Validate(Name, settings);

    public SettingsProblem? ValidateItemSettings(string kind, JsonObject settings) => null;
}
