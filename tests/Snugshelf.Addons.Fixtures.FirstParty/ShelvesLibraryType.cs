using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;

namespace Snugshelf.Addons.Fixtures.FirstParty;

/// <summary>The library type <c>shelves</c>: no folders and no items, a library of it only switches the CSP sources on.</summary>
public sealed class ShelvesLibraryType : ILibraryType
{
    public const string Name = "shelves";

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
