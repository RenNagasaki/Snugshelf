using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>
/// The library type <c>casts</c> (contract 1.6.0): no folders, no items and no own library view, so its libraries get the
/// core feed view and the feed source <c>fullfeed</c> may serve it (plan decisions 7 and 21).
/// </summary>
public sealed class CastsLibraryType : ILibraryType
{
    public const string Name = "casts";

    string ILibraryType.Name => Name;

    public IReadOnlyList<KindDescriptor> Kinds { get; } = [];

    public bool HasFolders => false;

    public bool HasItems => false;

    public ParsedPath? ParsePath(string relativePath) => null;

    public SettingsImpact LibrarySettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

    public SettingsImpact ItemSettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

    public SettingsProblem? ValidateLibrarySettings(JsonObject settings) => null;

    public SettingsProblem? ValidateItemSettings(string kind, JsonObject settings) => null;
}
