namespace Snugshelf.Server.Views.Resolution;

/// <summary>
/// The closed icon set of VIEWS.md 6.5, one meaning per symbol (D156). A view sends an icon only when it is in this set
/// and in the client's <c>icons</c>; otherwise the resolver shows the label as text.
/// </summary>
public static class ViewIcons
{
    public static readonly IReadOnlyList<string> All =
    [
        "play", "resume", "search", "heart", "heart-filled", "check", "plus", "more", "edit", "delete", "share", "bell", "bell-ring", "bell-off",
        "filter", "sort", "shuffle", "cast", "subtitles", "audio", "info", "settings", "back", "close", "warning", "error",
        "lock", "qr",
    ];

    private static readonly HashSet<string> Set = new(All, StringComparer.Ordinal);

    public static bool Contains(string? name) => name is not null && Set.Contains(name);
}
