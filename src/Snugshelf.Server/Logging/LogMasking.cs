using System.Text.RegularExpressions;

namespace Snugshelf.Server.Logging;

/// <summary>
/// Maskiert Tokens in Texten, bevor sie ins Log gehen (ARCHITECTURE §9): die Query-Parameter <c>st</c> und <c>token</c>
/// und das Token-Pfadsegment unter <c>/stream/{sessionId}/{st}/{rev}/</c>. Gilt für jeden Text, nicht nur für URLs.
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
        return StreamToken().Replace(masked, "${prefix}" + Mask);
    }

    // ?st=…, &token=…, auch URL-kodiert als %3F/%26 und in beliebiger Groß-/Kleinschreibung.
    [GeneratedRegex(@"(?<prefix>(?:[?&;]|%3[fF]|%26)(?:st|token)(?:=|%3[dD]))[^&\s""'#]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QueryToken();

    // /stream/{sessionId}/{st}/{rev}/… : das Segment nach der Session-ID ist das Token (D17).
    [GeneratedRegex(@"(?<prefix>/stream/[^/?#\s""']+/)[^/?#\s""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StreamToken();
}
