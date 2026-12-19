using System.Text.RegularExpressions;

namespace Snugshelf.Server.Logging;

/// <summary>
/// Maskiert Tokens in Texten, bevor sie ins Log gehen (ARCHITECTURE §9): die Query-Parameter <c>st</c> und <c>token</c>
/// und das Token-Pfadsegment unter <c>/stream/{sessionId}/{st}/{rev}/</c>. Gilt für jeden Text, nicht nur für URLs.
/// Live HLS: the viewer token segment of <c>/live/{channelId}/{lt}/...</c>; the signed-in viewer routes
/// <c>/live/{channelId}/viewers/{viewerId}</c> carry no token and stay as they are.
/// YouTube (D155 (i)): the OAuth query values (<c>code</c>, <c>state</c>, tokens, secret, verifier), Google API keys,
/// OAuth client secrets and access tokens anywhere in a text.
/// </summary>
public static partial class LogMasking
{
    public const string Mask = "***";

    public static string Apply(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0)
            return value;
        var masked = ApiKeyQuery().Replace(value, "${prefix}" + Mask);
        masked = ApiKey().Replace(masked, ApiKeyPrefix + Mask);
        masked = QueryToken().Replace(masked, "${prefix}" + Mask);
        masked = StreamToken().Replace(masked, "${prefix}" + Mask);
        masked = LiveToken().Replace(masked, "${prefix}" + Mask);
        masked = OAuthQuery().Replace(masked, "${prefix}" + Mask);
        return GoogleSecret().Replace(masked, Mask);
    }

    // OAuth callback and token exchange: ?code=, &state=, access/refresh tokens, client secret, PKCE verifier.
    [GeneratedRegex(@"(?<prefix>(?:[?&;]|%3[fF]|%26)(?:code|state|access_token|refresh_token|client_secret|code_verifier)(?:=|%3[dD]))[^&\s""'#]*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OAuthQuery();

    // Google API keys (AIza + 35), OAuth client secrets (GOCSPX-), access tokens (ya29.) and refresh tokens (1//).
    [GeneratedRegex(@"AIza[0-9A-Za-z_-]{35}|GOCSPX-[0-9A-Za-z_-]+|ya29\.[0-9A-Za-z._-]+|(?<![0-9A-Za-z/:])1//[0-9A-Za-z_-]+", RegexOptions.CultureInvariant)]
    private static partial Regex GoogleSecret();

    // ?st=…, &token=…, auch URL-kodiert als %3F/%26 und in beliebiger Groß-/Kleinschreibung.
    [GeneratedRegex(@"(?<prefix>(?:[?&;]|%3[fF]|%26)(?:st|token)(?:=|%3[dD]))[^&\s""'#]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QueryToken();

    // /stream/{sessionId}/{st}/{rev}/… : das Segment nach der Session-ID ist das Token (D17).
    [GeneratedRegex(@"(?<prefix>/stream/[^/?#\s""']+/)[^/?#\s""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StreamToken();

    private const string ApiKeyPrefix = "snk1_";

    // API keys (D138) anywhere in a text: query, path, header or message; trailing key characters go too.
    [GeneratedRegex(@"snk1_[A-Za-z0-9_-]{43}[A-Za-z0-9_-]*", RegexOptions.CultureInvariant)]
    private static partial Regex ApiKey();

    // ?api_key=... (m6-iptv): the whole value, also when it is not a well-formed key.
    [GeneratedRegex(@"(?<prefix>(?:[?&;]|%3[fF]|%26)api_key(?:=|%3[dD]))[^&\s]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ApiKeyQuery();

    [GeneratedRegex(@"(?<prefix>/live/[^/?#\s""']+/)(?!viewers/)[^/?#\s""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LiveToken();
}
