using System.Text.RegularExpressions;

namespace Snugshelf.Server.Logging;

/// <summary>
/// Maskiert Tokens in Texten, bevor sie ins Log gehen (ARCHITECTURE §9): die Query-Parameter <c>st</c> und <c>token</c>
/// und das Token-Pfadsegment unter <c>/stream/{sessionId}/{st}/{rev}/</c>. Gilt für jeden Text, nicht nur für URLs.
/// Live HLS: the viewer token segment of <c>/live/{channelId}/{lt}/...</c>; the signed-in viewer routes
/// <c>/live/{channelId}/viewers/{viewerId}</c> carry no token and stay as they are.
/// </summary>
public static partial class LogMasking
{
    public const string Mask = "***";

    public static string Apply(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0)
            return value;
        var masked = QueryToken().Replace(value, "${prefix}" + Mask);
        masked = StreamToken().Replace(masked, "${prefix}" + Mask);
        return LiveToken().Replace(masked, "${prefix}" + Mask);
    }

    // ?st=…, &token=…, auch URL-kodiert als %3F/%26 und in beliebiger Groß-/Kleinschreibung.
    [GeneratedRegex(@"(?<prefix>(?:[?&;]|%3[fF]|%26)(?:st|token)(?:=|%3[dD]))[^&\s""'#]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QueryToken();

    // /stream/{sessionId}/{st}/{rev}/… : das Segment nach der Session-ID ist das Token (D17).
    [GeneratedRegex(@"(?<prefix>/stream/[^/?#\s""']+/)[^/?#\s""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StreamToken();

    [GeneratedRegex(@"(?<prefix>/live/[^/?#\s""']+/)(?!viewers/)[^/?#\s""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LiveToken();
}
