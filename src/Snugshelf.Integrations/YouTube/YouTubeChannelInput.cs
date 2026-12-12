using System.Text.RegularExpressions;

namespace Snugshelf.Integrations.YouTube;

/// <summary>What a user typed to follow a channel: a channel id (<c>UC...</c>) or a handle (<c>@name</c>).</summary>
public abstract record YouTubeChannelRef
{
    public sealed record Id(string ChannelId) : YouTubeChannelRef;

    public sealed record Handle(string Name) : YouTubeChannelRef;
}

/// <summary>
/// Parses follow input (D155 (q)): <c>UC...</c>, <c>https://www.youtube.com/channel/UC...</c>, <c>@handle</c> and
/// <c>https://www.youtube.com/@handle</c>, with or without scheme, on <c>youtube.com</c>, <c>www.</c> and <c>m.</c>.
/// Legacy <c>/c/</c> and <c>/user/</c> URLs are refused: resolving them would need scraping.
/// </summary>
public static partial class YouTubeChannelInput
{
    public const int MaxInputLength = 500;

    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase) { "youtube.com", "www.youtube.com", "m.youtube.com" };

    public static bool IsChannelId(string? value) => value is not null && ChannelIdPattern().IsMatch(value);

    public static bool IsVideoId(string? value) => value is not null && VideoIdPattern().IsMatch(value);

    /// <summary><c>null</c> = not a channel reference.</summary>
    public static YouTubeChannelRef? Parse(string? input)
    {
        var text = input?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > MaxInputLength)
            return null;
        if (IsChannelId(text))
            return new YouTubeChannelRef.Id(text);
        if (text.StartsWith('@'))
            return HandleOf(text);
        var candidate = text.Contains("://", StringComparison.Ordinal) ? text : "https://" + text;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || !Hosts.Contains(uri.Host))
            return null;
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length >= 2 && segments[0] == "channel")
            return IsChannelId(segments[1]) ? new YouTubeChannelRef.Id(segments[1]) : null;
        if (segments.Length >= 1 && segments[0].StartsWith('@'))
            return HandleOf(Uri.UnescapeDataString(segments[0]));
        return null;
    }

    private static YouTubeChannelRef.Handle? HandleOf(string text) => HandlePattern().IsMatch(text) ? new YouTubeChannelRef.Handle(text) : null;

    [GeneratedRegex("^UC[A-Za-z0-9_-]{22}$", RegexOptions.CultureInvariant)]
    private static partial Regex ChannelIdPattern();

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$", RegexOptions.CultureInvariant)]
    private static partial Regex VideoIdPattern();

    // YouTube handles: 3 to 30 letters, digits, underscores, hyphens or periods (letters of any script).
    [GeneratedRegex(@"^@[\p{L}\p{N}._-]{3,30}$", RegexOptions.CultureInvariant)]
    private static partial Regex HandlePattern();
}
