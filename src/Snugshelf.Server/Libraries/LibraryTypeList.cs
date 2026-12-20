using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Libraries;

/// <summary>
/// Answer of <c>GET /library-types</c>: every library type registered at this start in registry order (built-ins, then
/// addon types by addon id).
/// </summary>
public sealed record LibraryTypeList(IReadOnlyList<LibraryTypeView> Types);

/// <summary>
/// One registered library type. <c>AddonId</c>: <c>null</c> for a built-in type. <c>Label</c>: the localized name (an
/// addon's <c>libraryTypes.&lt;name&gt;</c> translation). <c>HasFolders</c>/<c>HasItems</c>: the type reads folders and
/// holds items. <c>Listed</c>, <c>FillerCapable</c>: some kind has the flag; <c>Series</c>: some kind is a series;
/// <c>ContentKind</c>: the content kind of its top-level kinds (<c>null</c> for none or two).
/// </summary>
public sealed record LibraryTypeView(
    string Name,
    string? AddonId,
    string Label,
    bool HasFolders,
    bool HasItems,
    bool Listed,
    bool FillerCapable,
    bool Series,
    ContentKind? ContentKind,
    IReadOnlyList<LibraryTypeKindView> Kinds);

/// <summary>
/// One item kind of a library type (D165). <c>Flags</c>: <c>progress</c>, <c>listed</c>, <c>fillerCapable</c>.
/// <c>Engine</c>: the native engine of a playable kind (ADDONS.md 5.3), <c>null</c> for containers and kinds without one.
/// </summary>
public sealed record LibraryTypeKindView(string Name, ItemKindRole Role, IReadOnlyList<string> Flags, ContentKind? ContentKind, string? Engine);

/// <summary>Builds <see cref="LibraryTypeList"/> from the frozen registry in the request language.</summary>
public sealed class LibraryTypeListing(ILibraryTypeRegistry libraryTypes, AddonRegistry addons, IServerTexts texts)
{
    // A built-in type has its name under this prefix in library-types.json; a test type without one shows its name.
    private const string BuiltInLabelPrefix = "library_types.";
    private const string TextFallback = "en";

    public LibraryTypeList List(string language)
    {
        var types = new List<LibraryTypeView>();
        foreach (var handler in libraryTypes.All)
        {
            types.Add(new LibraryTypeView(
                handler.LibraryType,
                handler.AddonId,
                Label(handler, language),
                handler.HasFolders,
                handler.HasItems,
                handler.Kinds.Any(k => k.Flags.HasFlag(ItemKindFlags.Listed)),
                handler.Kinds.Any(k => k.Flags.HasFlag(ItemKindFlags.FillerCapable)),
                handler.Kinds.Any(k => k.Role == ItemKindRole.Series),
                libraryTypes.ContentKindOf(handler.LibraryType),
                [.. handler.Kinds.Select(k => new LibraryTypeKindView(k.Kind.Value, k.Role, Flags(k.Flags), k.ContentKind, k.Engine))]));
        }
        return new LibraryTypeList(types);
    }

    private string Label(ILibraryTypeHandler handler, string language)
    {
        if (handler.AddonId is { } addonId)
        {
            var addon = addons.Addons.FirstOrDefault(a => a.Id == addonId);
            return addon is null ? handler.LibraryType : addon.Texts.Format(language, "libraryTypes." + handler.LibraryType);
        }
        var key = BuiltInLabelPrefix + handler.LibraryType;
        return texts.Contains(TextFallback, key) ? texts.Format(language, key) : handler.LibraryType;
    }

    private static IReadOnlyList<string> Flags(ItemKindFlags flags)
    {
        var names = new List<string>(3);
        if (flags.HasFlag(ItemKindFlags.Progress))
            names.Add("progress");
        if (flags.HasFlag(ItemKindFlags.Listed))
            names.Add("listed");
        if (flags.HasFlag(ItemKindFlags.FillerCapable))
            names.Add("fillerCapable");
        return names;
    }
}
