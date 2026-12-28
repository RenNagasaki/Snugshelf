namespace Snugshelf.Server.Addons.Http;

/// <summary>The public address of the server as the client of a request reaches it.</summary>
public static class ServerUrls
{
    /// <summary><c>Http:BaseUrl</c> (a proxy may strip the prefix), else the path base of the request; empty at the root.</summary>
    public static string BasePath(HttpRequest request, string? baseUrl)
    {
        ArgumentNullException.ThrowIfNull(request);
        return string.IsNullOrEmpty(baseUrl) ? request.PathBase.ToUriComponent() : baseUrl;
    }

    /// <summary>Scheme and <c>Host</c> of the request, <see cref="BasePath"/>, then <paramref name="path"/> (with a leading <c>/</c>).</summary>
    public static string Absolute(HttpRequest request, string? baseUrl, string path)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Scheme + "://" + request.Host.ToUriComponent() + BasePath(request, baseUrl) + path;
    }
}
