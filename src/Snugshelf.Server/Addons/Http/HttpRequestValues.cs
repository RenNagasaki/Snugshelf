using System.Globalization;

namespace Snugshelf.Server.Addons.Http;

/// <summary>Route and query values of a request in the shape of <c>AddonRequest</c>.</summary>
internal static class HttpRequestValues
{
    public static IReadOnlyDictionary<string, string> Route(HttpRequest request) => request.RouteValues
        .Where(v => v.Value is not null)
        .ToDictionary(v => v.Key, v => Convert.ToString(v.Value, CultureInfo.InvariantCulture)!, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> Query(HttpRequest request, string name) =>
        request.Query.TryGetValue(name, out var values) ? [.. values.OfType<string>()] : [];
}
