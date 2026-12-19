using System.Text.Json.Nodes;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;

namespace Snugshelf.LibraryTypes.Video;

/// <summary>Clips libraries: no setting affects the identity of a clip.</summary>
public sealed class ClipsHandler : ILibraryTypeHandler
{
    public string LibraryType => LibraryTypeNames.Clips;

    public IReadOnlyList<ItemKindDescriptor> Kinds { get; } = [VideoKindDescriptors.Clip];

    public IdentityImpact SettingsAffectIdentity(JsonObject? oldSettings, JsonObject? newSettings) => IdentityImpact.None;

    public IdentityImpact ItemSettingsAffectIdentity(JsonObject? oldExtra, JsonObject? newExtra) => IdentityImpact.None;

    public ParsedMediaPath? ParsePath(string relativePath) => ClipPathParser.Parse(relativePath);
}
