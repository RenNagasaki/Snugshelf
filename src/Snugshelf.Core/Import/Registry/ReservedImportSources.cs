namespace Snugshelf.Core.Import.Registry;

/// <summary>
/// An import source of a first-party addon that keeps the bare type <paramref name="Type"/> it was stored with while it was
/// built in, at every start and also while that addon is off.
/// </summary>
public sealed record ReservedImportSource(string AddonId, string Name, string Type);

/// <summary>
/// The one table of <see cref="ReservedImportSource"/> and the one place that builds a stored <c>ImportSource.Type</c> or
/// takes it apart. Every other source, also one with a reserved name in another addon, is <c>&lt;addonId&gt;:&lt;name&gt;</c>.
/// </summary>
public static class ReservedImportSources
{
    public const string PlexAddonId = "snugshelf.plex";

    public static IReadOnlyList<ReservedImportSource> All { get; } = [new(PlexAddonId, "plex", "plex")];

    /// <summary>The stored type of the source <paramref name="name"/> of <paramref name="addonId"/>.</summary>
    public static string TypeOf(string addonId, string name)
    {
        ArgumentNullException.ThrowIfNull(addonId);
        ArgumentNullException.ThrowIfNull(name);
        return All.FirstOrDefault(r => r.AddonId == addonId && r.Name == name)?.Type ?? TypePrefix(addonId) + name;
    }

    /// <summary>What every type of <paramref name="addonId"/> starts with, except its <see cref="TypesOf"/>.</summary>
    public static string TypePrefix(string addonId)
    {
        ArgumentNullException.ThrowIfNull(addonId);
        return addonId + ":";
    }

    /// <summary>The reserved types of <paramref name="addonId"/>, empty for every other addon.</summary>
    public static IReadOnlyList<string> TypesOf(string addonId)
    {
        ArgumentNullException.ThrowIfNull(addonId);
        return [.. All.Where(r => r.AddonId == addonId).Select(r => r.Type)];
    }

    public static bool IsReserved(string type) => All.Any(r => r.Type == type);

    /// <summary>
    /// The WebUI label key of a registered type: <c>types.&lt;type&gt;</c> for a built-in and a reserved type,
    /// <c>importSources.&lt;name&gt;</c> of its addon otherwise.
    /// </summary>
    public static string LabelKey(ImportSourceTypeInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return info.BuiltIn || IsReserved(info.Type) ? "types." + info.Type : "importSources." + info.Type[TypePrefix(info.AddonId).Length..];
    }
}
