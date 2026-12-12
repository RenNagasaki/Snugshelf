using System.Text.Json.Nodes;
using Snugshelf.Core.Libraries;

namespace Snugshelf.LibraryTypes.Video;

/// <summary>
/// YouTube libraries (D155 (i)): no folders and no items; followed channels and their videos live in their own tables
/// and pages. Never scanned, refreshed or part of hubs, search, deletion rules or import.
/// </summary>
public sealed class YouTubeHandler : ILibraryTypeHandler
{
    public string LibraryType => LibraryTypeNames.YouTube;

    public bool HasFolders => false;

    public bool HasItems => false;

    public IdentityImpact SettingsAffectIdentity(JsonObject? oldSettings, JsonObject? newSettings) => IdentityImpact.None;

    public IdentityImpact ItemSettingsAffectIdentity(JsonObject? oldExtra, JsonObject? newExtra) => IdentityImpact.None;

    public ParsedMediaPath? ParsePath(string relativePath) => null;
}
