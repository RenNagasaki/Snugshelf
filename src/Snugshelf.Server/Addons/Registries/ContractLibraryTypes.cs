using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>The built-in contract library types registered as <see cref="ILibraryType"/> services (the video types, test types).</summary>
public sealed class ServiceLibraryTypes(IEnumerable<ILibraryType> types) : IBuiltInLibraryTypes
{
    public IReadOnlyList<ILibraryType> LibraryTypes { get; } = [.. types];
}

/// <summary>
/// The one host adapter of contract library types (D168 (2)): turns every <see cref="ILibraryType"/>, built-in or of a
/// loaded addon, into the core's <see cref="ILibraryTypeHandler"/> and freezes <see cref="LibraryTypeRegistry"/> with
/// them (built-ins in registration order, then addons by id and registration order). Called once by the start right
/// after step 8a.
/// </summary>
public sealed class ContractLibraryTypes(
    IEnumerable<IBuiltInLibraryTypes> builtIns,
    AddonRegistry addons,
    LibraryTypeRegistry registry,
    AddonFailureGuard guard)
{
    public void Freeze()
    {
        var handlers = new List<ILibraryTypeHandler>();
        foreach (var type in builtIns.SelectMany(s => s.LibraryTypes))
            handlers.Add(BuiltIn(type));
        foreach (var (addon, type) in addons.LibraryTypes)
            handlers.Add(new ContractLibraryTypeHandler(type.Type, type.Kinds, addon.Id, guard));
        registry.Freeze(handlers);
    }

    /// <summary>A built-in contract library type as the core sees it; its members run unguarded like other core code.</summary>
    public static ILibraryTypeHandler BuiltIn(ILibraryType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return new ContractLibraryTypeHandler(type, type.Kinds, null, null);
    }

    /// <summary>The core descriptor of a contract kind; the role, flag and content values are the core's (D165).</summary>
    public static ItemKindDescriptor Describe(KindDescriptor kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        var role = kind.Role switch
        {
            KindRole.Standalone => ItemKindRole.Standalone,
            KindRole.Series => ItemKindRole.Series,
            KindRole.SeriesGroup => ItemKindRole.SeriesGroup,
            _ => ItemKindRole.SeriesEntry,
        };
        ContentKind? content = kind.Content switch
        {
            KindContent.Movie => ContentKind.Movie,
            KindContent.Series => ContentKind.Series,
            _ => null,
        };
        return new ItemKindDescriptor(ItemKind.Parse(kind.Name), role, (ItemKindFlags)(int)kind.Flags, content, kind.Engine);
    }
}

/// <summary>
/// A contract library type as the core sees it. Addon members run guarded (<see cref="AddonFailureGuard"/>): a throwing
/// parser makes that file a scan error with the addon id, a throwing settings check refuses the settings, a throwing
/// impact counts as none. A parse result breaking decision 8 (one standalone level, or series &gt; series group &gt;
/// series entry, of the type's own kinds) is a scan error too.
/// </summary>
internal sealed class ContractLibraryTypeHandler : ILibraryTypeHandler
{
    private readonly ILibraryType _type;
    private readonly AddonFailureGuard? _guard;
    private readonly Dictionary<string, ItemKindDescriptor> _byName;

    public ContractLibraryTypeHandler(ILibraryType type, IReadOnlyList<KindDescriptor> kinds, string? addonId, AddonFailureGuard? guard)
    {
        _type = type;
        _guard = guard;
        AddonId = addonId;
        LibraryType = type.Name;
        Kinds = [.. kinds.Select(ContractLibraryTypes.Describe)];
        _byName = Kinds.ToDictionary(k => k.Kind.Value, StringComparer.Ordinal);
        (HasFolders, HasItems) = Guarded("capabilities", () => (type.HasFolders, type.HasItems), _ => (true, true));
        DefaultMetadataProviders = Guarded("default metadata providers",
            () => (IReadOnlyList<string>)[.. (type.DefaultMetadataProviders ?? []).OfType<string>()], _ => []);
    }

    public string LibraryType { get; }

    public string? AddonId { get; }

    public bool HasFolders { get; }

    public bool HasItems { get; }

    public IReadOnlyList<ItemKindDescriptor> Kinds { get; }

    public IReadOnlyList<string> DefaultMetadataProviders { get; }

    public IdentityImpact SettingsAffectIdentity(JsonObject? oldSettings, JsonObject? newSettings) =>
        Impact(Guarded("library settings impact", () => _type.LibrarySettingsImpact(oldSettings, newSettings), _ => SettingsImpact.None));

    public IdentityImpact ItemSettingsAffectIdentity(JsonObject? oldExtra, JsonObject? newExtra) =>
        Impact(Guarded("item settings impact", () => _type.ItemSettingsImpact(oldExtra, newExtra), _ => SettingsImpact.None));

    public SettingsError? ValidateLibrarySettings(JsonObject settings) =>
        Guarded("library settings check", () => Problem(_type.ValidateLibrarySettings(settings)), Failed);

    public SettingsError? ValidateItemSettings(ItemKind kind, JsonObject settings) =>
        Guarded("item settings check", () => Problem(_type.ValidateItemSettings(kind.Value, settings)), Failed);

    public ParsedMediaPath? ParsePath(string relativePath)
    {
        ParsedPath? parsed;
        try
        {
            parsed = _type.ParsePath(relativePath);
        }
        catch (Exception e) when (AddonId is not null && _guard is not null)
        {
            _guard.Report(AddonId, $"the parser of library type '{LibraryType}'", e);
            throw new LibraryPathParseException(AddonId,
                $"Library type '{LibraryType}' of addon {AddonId} failed on '{relativePath}': {e.GetType().Name}: {e.Message}", e);
        }
        if (parsed is null)
            return null;
        if (!IsValidChain(parsed.Levels))
        {
            var message = $"Library type '{LibraryType}' placed '{relativePath}' in the chain "
                + $"[{string.Join(" > ", parsed.Levels.Select(l => l.Kind))}], which is not one standalone level or series > series-group > series-entry of its kinds.";
            var error = new LibraryPathParseException(AddonId, message);
            if (AddonId is not null)
                _guard?.Report(AddonId, $"the parser of library type '{LibraryType}'", error);
            throw error;
        }
        return new ParsedMediaPath([.. parsed.Levels.Select(Level)], parsed.AnchorKey, parsed.VersionName, parsed.PartNumber, parsed.StackKey);
    }

    private bool IsValidChain(IReadOnlyList<ParsedLevel> levels)
    {
        var roles = new List<ItemKindRole>(levels.Count);
        foreach (var level in levels)
        {
            if (!_byName.TryGetValue(level.Kind, out var descriptor))
                return false;
            roles.Add(descriptor.Role);
        }
        return roles is [ItemKindRole.Standalone]
            or [ItemKindRole.Series, ItemKindRole.SeriesGroup, ItemKindRole.SeriesEntry];
    }

    private static ParsedItem Level(ParsedLevel level)
    {
        Dictionary<string, int>? extra = null;
        if (level.IndexNumberEnd is { } end)
            (extra ??= new(StringComparer.Ordinal))[ParsedItemExtras.IndexNumberEnd] = end;
        foreach (var (key, value) in level.Extra)
            (extra ??= new(StringComparer.Ordinal)).TryAdd(key, value);
        return new ParsedItem(ItemKind.Parse(level.Kind), level.Title, level.Year, level.IndexNumber, level.ParentIndexNumber,
            level.ExternalIds.Count > 0 ? level.ExternalIds : null, extra);
    }

    private static IdentityImpact Impact(SettingsImpact impact) => impact switch
    {
        SettingsImpact.Rematch => IdentityImpact.Rematch,
        SettingsImpact.RefreshThenRematch => IdentityImpact.RefreshThenRematch,
        _ => IdentityImpact.None,
    };

    /// <summary>
    /// The core error of a refused setting; its field keeps the settings key as validated (D173). An addon field takes the
    /// addon's translation of its code, a built-in field (English detail only) the default setting text.
    /// </summary>
    private SettingsError? Problem(SettingsProblem? problem)
    {
        if (problem is null)
            return null;
        var code = AddonId is null ? problem.Code : AddonId + "." + problem.Code;
        var field = problem.Field is { Length: > 0 } name
            ? new ProblemField(name, AddonId is null ? ProblemText.Of("problems.item.setting_invalid") : null, AddonId is null ? null : code, problem.Detail)
            : null;
        return new SettingsError(code, problem.Detail ?? problem.Code, Field: field);
    }

    private SettingsError? Failed(Exception exception) =>
        new(AddonErrors.Failed, $"Addon {AddonId} failed checking the settings of library type '{LibraryType}'.");

    private T Guarded<T>(string what, Func<T> action, Func<Exception, T> fallback) =>
        AddonId is null || _guard is null ? action() : _guard.Run(AddonId, $"the {what} of library type '{LibraryType}'", action, fallback);
}
