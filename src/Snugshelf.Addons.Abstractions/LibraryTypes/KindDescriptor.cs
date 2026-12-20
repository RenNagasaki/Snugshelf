namespace Snugshelf.Addons.Abstractions.LibraryTypes;

/// <summary>
/// The neutral role of an item kind (ADDONS.md 2.2, D165). Container = <see cref="Series"/> and <see cref="SeriesGroup"/>;
/// playable = <see cref="Standalone"/> and <see cref="SeriesEntry"/>; top level = <see cref="Standalone"/> and
/// <see cref="Series"/>. A parse result is one <see cref="Standalone"/> level, or <see cref="Series"/> &gt;
/// <see cref="SeriesGroup"/> &gt; <see cref="SeriesEntry"/>.
/// </summary>
public enum KindRole
{
    /// <summary>A playable top-level title (<c>standalone</c>).</summary>
    Standalone,

    /// <summary>A container top-level title (<c>series</c>).</summary>
    Series,

    /// <summary>A numbered container below a series (<c>series-group</c>).</summary>
    SeriesGroup,

    /// <summary>A numbered playable below a group (<c>series-entry</c>).</summary>
    SeriesEntry,
}

/// <summary>Flags per item kind (D165); the values equal the core's.</summary>
[Flags]
public enum KindFlags
{
    None = 0,

    /// <summary>Tracks position and watched state.</summary>
    Progress = 1,

    /// <summary>Appears in item lists, browse, search, home and the other listings.</summary>
    Listed = 2,

    /// <summary>May serve as a Live TV filler.</summary>
    FillerCapable = 4,
}

/// <summary>What a top-level kind is for catalogue providers and media managers (D165).</summary>
public enum KindContent
{
    Movie,
    Series,
}

/// <summary>Role sets of <see cref="KindRole"/>.</summary>
public static class KindRoles
{
    public static bool IsPlayable(this KindRole role) => role is KindRole.Standalone or KindRole.SeriesEntry;

    public static bool IsContainer(this KindRole role) => role is KindRole.Series or KindRole.SeriesGroup;

    public static bool IsTopLevel(this KindRole role) => role is KindRole.Standalone or KindRole.Series;

    /// <summary>
    /// True when <paramref name="roles"/> allow at least one valid chain: a <see cref="KindRole.Standalone"/> kind, or
    /// one kind of each of <see cref="KindRole.Series"/>, <see cref="KindRole.SeriesGroup"/> and <see cref="KindRole.SeriesEntry"/>.
    /// </summary>
    public static bool FormChain(IEnumerable<KindRole> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        var set = roles.ToHashSet();
        return set.Contains(KindRole.Standalone)
            || (set.Contains(KindRole.Series) && set.Contains(KindRole.SeriesGroup) && set.Contains(KindRole.SeriesEntry));
    }
}

/// <summary>
/// The name rule of library types and item kinds (ADDONS.md 3, D165): <c>^[a-z0-9][a-z0-9-]{0,31}$</c>. Neither is
/// prefixed with the addon id; a name another library type already registered refuses the later addon.
/// </summary>
public static class LibraryTypeRules
{
    public const string NamePattern = "^[a-z0-9][a-z0-9-]{0,31}$";

    public const int MaxNameLength = 32;

    public static bool IsValidName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength || name[0] == '-')
            return false;
        foreach (var c in name)
        {
            if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '-'))
                return false;
        }
        return true;
    }
}

/// <summary>
/// The native engines a playable kind can name (ADDONS.md 5.3). An addon cannot add an engine; a client without it gets
/// the fallback of VIEWS.md 6.4.
/// </summary>
public static class Engines
{
    public const string VideoPlayer = "video-player";
    public const string AudioPlayer = "audio-player";
    public const string PageReader = "page-reader";
    public const string EpubReader = "epub-reader";
    public const string YouTubeEmbed = "youtube-embed";

    public static IReadOnlyList<string> All { get; } = [VideoPlayer, AudioPlayer, PageReader, EpubReader, YouTubeEmbed];

    public static bool IsKnown(string? engine) => engine is not null && All.Contains(engine, StringComparer.Ordinal);
}

/// <summary>
/// How a library type registers one item kind (ADDONS.md 2.2): name (<see cref="LibraryTypeRules.NamePattern"/>, stored
/// in <c>Item.Kind</c> and answered by the API), role, flags, content kind (top-level kinds catalogue providers know,
/// else <c>null</c>) and the engine a playable kind plays with. A playable role needs an engine from
/// <see cref="Engines"/>, a container role has none; anything else throws <see cref="ArgumentException"/>.
/// </summary>
public sealed record KindDescriptor
{
    public KindDescriptor(string name, KindRole role, KindFlags flags, KindContent? content = null, string? engine = null)
    {
        if (!LibraryTypeRules.IsValidName(name))
            throw new ArgumentException($"Kind '{name}' does not match {LibraryTypeRules.NamePattern}.", nameof(name));
        if (!Enum.IsDefined(role))
            throw new ArgumentException($"Kind '{name}': role {role} is unknown.", nameof(role));
        if ((flags & ~(KindFlags.Progress | KindFlags.Listed | KindFlags.FillerCapable)) != 0)
            throw new ArgumentException($"Kind '{name}': flags {flags} are unknown.", nameof(flags));
        if (content is { } kind && !Enum.IsDefined(kind))
            throw new ArgumentException($"Kind '{name}': content kind {kind} is unknown.", nameof(content));
        if (role.IsPlayable())
        {
            if (engine is null)
                throw new ArgumentException($"Kind '{name}' has the playable role {role} and needs an engine.", nameof(engine));
            if (!Engines.IsKnown(engine))
                throw new ArgumentException($"Kind '{name}': engine '{engine}' is not one of {string.Join(", ", Engines.All)}.", nameof(engine));
        }
        else if (engine is not null)
        {
            throw new ArgumentException($"Kind '{name}' has the container role {role} and takes no engine.", nameof(engine));
        }
        Name = name;
        Role = role;
        Flags = flags;
        Content = content;
        Engine = engine;
    }

    public string Name { get; }

    public KindRole Role { get; }

    public KindFlags Flags { get; }

    public KindContent? Content { get; }

    /// <summary>The engine of a playable kind, <c>null</c> for a container.</summary>
    public string? Engine { get; }
}
