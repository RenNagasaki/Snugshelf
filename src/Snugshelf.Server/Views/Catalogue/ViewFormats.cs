namespace Snugshelf.Server.Views.Catalogue;

/// <summary>
/// The view format majors this server serves (VIEWS.md 7.1), listed in <c>GET /system/info</c> as <c>viewFormats</c>.
/// Injectable so tests can serve other majors.
/// </summary>
public interface IViewFormats
{
    /// <summary>Served majors, ascending.</summary>
    IReadOnlyList<int> Served { get; }

    /// <summary>Oldest client version of <paramref name="platform"/> that reads a served major; null while none is known.</summary>
    string? MinClientVersion(string platform);
}

/// <summary>Default: format 1 only, no minimum client version (no older major was retired yet).</summary>
public sealed class ViewFormats(IReadOnlyList<int> served, IReadOnlyDictionary<string, string>? minClientVersions = null) : IViewFormats
{
    public static readonly IReadOnlyList<int> Default = [1];

    public ViewFormats()
        : this(Default)
    {
    }

    public IReadOnlyList<int> Served { get; } = [.. served.Distinct().Order()];

    public string? MinClientVersion(string platform) =>
        minClientVersions is not null && minClientVersions.TryGetValue(platform, out var version) ? version : null;
}

public static class ViewFormatsExtensions
{
    /// <summary>The highest major both serve, null when none is shared (406 <c>view.format_unsupported</c>).</summary>
    public static int? Choose(this IViewFormats formats, IEnumerable<int> clientFormats)
    {
        ArgumentNullException.ThrowIfNull(formats);
        ArgumentNullException.ThrowIfNull(clientFormats);
        var shared = clientFormats.Intersect(formats.Served).ToList();
        return shared.Count == 0 ? null : shared.Max();
    }
}
