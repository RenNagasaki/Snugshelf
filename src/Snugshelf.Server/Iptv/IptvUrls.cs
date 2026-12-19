using Microsoft.AspNetCore.Http;

namespace Snugshelf.Server.Iptv;

/// <summary>
/// Absolute URLs of the IPTV routes, each carrying the key in <c>api_key</c>: clients cannot send headers on follow-up
/// requests. Prefix from <c>Http:BaseUrl</c>, never <c>Request.PathBase</c>, because a proxy may pass the prefix on or
/// cut it off (work package m6-iptv, decision 7).
/// </summary>
public sealed class IptvUrls
{
    private readonly string _origin;
    private readonly string _root;
    private readonly string _keyQuery;

    public IptvUrls(string scheme, HostString host, string? baseUrl, string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(scheme);
        ArgumentException.ThrowIfNullOrEmpty(key);
        _origin = scheme + "://" + host.ToUriComponent() + NormalizeBaseUrl(baseUrl);
        _root = _origin + "/api/v1/iptv";
        _keyQuery = "?api_key=" + Uri.EscapeDataString(key);
    }

    public static IptvUrls From(HttpRequest request, string? baseUrl, string key)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new IptvUrls(request.Scheme, request.Host, baseUrl, key);
    }

    /// <summary>An absolute URL for a path relative to <c>Http:BaseUrl</c>, such as <c>LivePlay.Url</c>; no key added.</summary>
    public string FromBase(string baseRelativePath)
    {
        ArgumentNullException.ThrowIfNull(baseRelativePath);
        return _origin + "/" + baseRelativePath.TrimStart('/');
    }

    public string Playlist() => _root + "/channels.m3u" + _keyQuery;

    public string Guide() => _root + "/guide.xml" + _keyQuery;

    public string Stream(Guid channelId) => _root + "/channels/" + channelId.ToString("D") + "/stream.m3u8" + _keyQuery;

    public string Logo(Guid channelId, string hash)
    {
        ArgumentException.ThrowIfNullOrEmpty(hash);
        return _root + "/channels/" + channelId.ToString("D") + "/logo" + _keyQuery + "&v=" + Uri.EscapeDataString(hash);
    }

    private static string NormalizeBaseUrl(string? baseUrl)
    {
        var trimmed = baseUrl?.Trim().Trim('/');
        return string.IsNullOrEmpty(trimmed) ? "" : "/" + trimmed;
    }
}
