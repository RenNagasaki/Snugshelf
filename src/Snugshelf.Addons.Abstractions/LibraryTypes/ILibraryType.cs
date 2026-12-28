using System.Text.Json.Nodes;

namespace Snugshelf.Addons.Abstractions.LibraryTypes;

/// <summary>
/// A library type (contract 1.3.0, ADDONS.md 1.1 and 5.2), registered with <c>IAddonBuilder.AddLibraryType</c> and listed
/// in the manifest's <c>contributes.libraryTypes</c>; the types that ship with the server implement it too. The host reads
/// <see cref="Kinds"/> once at load; the type name, its kinds and its label (translation <c>libraryTypes.&lt;name&gt;</c>,
/// <c>en</c> required) are fixed for the whole start. Resolved once as a singleton from the addon's provider; every member
/// is a pure function without file access.
/// </summary>
public interface ILibraryType
{
    /// <summary>The type name (<see cref="LibraryTypeRules.NamePattern"/>), equal to the name it is registered with.</summary>
    string Name { get; }

    /// <summary>
    /// The item kinds of this type, each with role, flags, content kind and engine. With items they allow at least one
    /// valid chain (<see cref="KindRoles.FormChain"/>); without items (<see cref="HasItems"/> false) the list is empty.
    /// </summary>
    IReadOnlyList<KindDescriptor> Kinds { get; }

    /// <summary>Libraries of this type have folders.</summary>
    bool HasFolders { get; }

    /// <summary>Libraries of this type hold items; without, scan, refresh and trickplay are refused and the type serves its own views.</summary>
    bool HasItems { get; }

    /// <summary>
    /// Where the file at <paramref name="relativePath"/> (relative to the library folder, separator <c>/</c>) belongs;
    /// <c>null</c> for a file that is no media of this type (subtitles, side files, samples) or cannot be placed.
    /// </summary>
    ParsedPath? ParsePath(string relativePath);

    /// <summary>What a change of the library settings means for the identity of its items.</summary>
    SettingsImpact LibrarySettingsImpact(JsonObject? oldSettings, JsonObject? newSettings);

    /// <summary>What a change of an item's own settings (<c>Item.ExtraJson</c>) means for its identity.</summary>
    SettingsImpact ItemSettingsImpact(JsonObject? oldSettings, JsonObject? newSettings);

    /// <summary>The first problem of the library settings, <c>null</c> when they are valid.</summary>
    SettingsProblem? ValidateLibrarySettings(JsonObject settings);

    /// <summary>The first problem of the settings of an item of <paramref name="kind"/>, <c>null</c> when they are valid.</summary>
    SettingsProblem? ValidateItemSettings(string kind, JsonObject settings);

    /// <summary>
    /// The metadata provider ids a library of this type uses while its setting <c>MetadataProviders</c> is absent, in order
    /// (contract 1.4.0); ids that are not registered at the start or serve no kind of the type are dropped.
    /// </summary>
    IReadOnlyList<string> DefaultMetadataProviders => [];
}

/// <summary>The consequence of a changed setting for the identity of the items (D48).</summary>
public enum SettingsImpact
{
    None,

    /// <summary>A rematch of the items right away.</summary>
    Rematch,

    /// <summary>A metadata refresh in the new order first, then a rematch.</summary>
    RefreshThenRematch,
}

/// <summary>
/// A refused setting: the local problem <see cref="Code"/> (no whitespace; the host answers 400
/// <c>&lt;addonId&gt;.&lt;code&gt;</c>), the settings key it concerns and an optional English detail for the log and
/// for clients without a translation of the code.
/// </summary>
public sealed record SettingsProblem
{
    public SettingsProblem(string code, string? field = null, string? detail = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        if (code.Any(char.IsWhiteSpace))
            throw new ArgumentException("A problem code contains no whitespace.", nameof(code));
        Code = code;
        Field = field;
        Detail = detail;
    }

    public string Code { get; }

    public string? Field { get; }

    public string? Detail { get; }
}
