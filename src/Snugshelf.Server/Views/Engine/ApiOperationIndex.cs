using Microsoft.AspNetCore.Routing.Patterns;

namespace Snugshelf.Server.Views.Engine;

/// <summary>
/// The operations of the running host by <c>operationId</c> (endpoint name), read from its endpoint data source and
/// rebuilt when the endpoints change (addon endpoints appear at start step 15): the host operations and the named addon
/// endpoints (<c>&lt;addonId&gt;:&lt;name&gt;</c>, contract 1.3.0). The view URL guard asks it whether a
/// <c>source</c>, <c>call</c> or <c>submit</c> names a real operation with the right method and a matching path.
/// </summary>
public sealed class ApiOperationIndex(EndpointDataSource endpoints)
{
    public const string ApiPrefix = "/api/v1/";

    private readonly Lock _gate = new();
    private Dictionary<string, List<(string Method, RoutePattern Pattern)>>? _operations;
    private Microsoft.Extensions.Primitives.IChangeToken? _token;

    /// <summary>
    /// Whether <paramref name="operation"/> exists with <paramref name="method"/> and, when <paramref name="url"/> is set,
    /// whether the URL starts with <c>/api/v1/</c> and its path matches the operation's route pattern.
    /// </summary>
    public bool Matches(string operation, string method, string? url)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(method);
        if (url is not null && !url.StartsWith(ApiPrefix, StringComparison.Ordinal))
            return false;
        if (!Operations().TryGetValue(operation, out var candidates))
            return false;
        var path = url is null ? null : Path(url);
        return candidates.Any(c => string.Equals(c.Method, method, StringComparison.OrdinalIgnoreCase) && (path is null || PathMatches(c.Pattern, path)));
    }

    /// <summary>The addon of a named addon endpoint's operation id (<c>&lt;addonId&gt;:&lt;name&gt;</c>), <c>null</c> for a host operation.</summary>
    public static string? AddonOf(string operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var colon = operation.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? operation[..colon] : null;
    }

    private Dictionary<string, List<(string Method, RoutePattern Pattern)>> Operations()
    {
        lock (_gate)
        {
            if (_operations is not null && _token is { HasChanged: false })
                return _operations;
            _token = endpoints.GetChangeToken();
            var operations = new Dictionary<string, List<(string, RoutePattern)>>(StringComparer.Ordinal);
            foreach (var endpoint in endpoints.Endpoints.OfType<RouteEndpoint>())
            {
                if (endpoint.Metadata.GetMetadata<IEndpointNameMetadata>() is not { } name
                    || endpoint.Metadata.GetMetadata<IHttpMethodMetadata>() is not { } methods)
                    continue;
                if (!operations.TryGetValue(name.EndpointName, out var list))
                    operations[name.EndpointName] = list = [];
                list.AddRange(methods.HttpMethods.Select(m => (m, endpoint.RoutePattern)));
            }
            return _operations = operations;
        }
    }

    private static string[] Path(string url)
    {
        var end = url.IndexOfAny(['?', '#']);
        var path = end < 0 ? url : url[..end];
        return [.. path.Trim('/').Split('/').Select(Uri.UnescapeDataString)];
    }

    /// <summary>Literal segments compare case-insensitively like ASP.NET routing; parameters take one non-empty segment, <c>guid</c>/<c>int</c>/<c>long</c> checked.</summary>
    private static bool PathMatches(RoutePattern pattern, string[] path)
    {
        var segments = pattern.PathSegments;
        for (var i = 0; i < segments.Count; i++)
        {
            var parts = segments[i].Parts;
            if (parts is [RoutePatternParameterPart { IsCatchAll: true }])
                return true;
            if (i >= path.Length)
                return parts is [RoutePatternParameterPart { IsOptional: true }] && i == segments.Count - 1;
            var ok = parts switch
            {
                [RoutePatternLiteralPart literal] => string.Equals(literal.Content, path[i], StringComparison.OrdinalIgnoreCase),
                [RoutePatternParameterPart parameter] => path[i].Length > 0 && Satisfies(parameter, path[i]),
                _ => path[i].Length > 0,
            };
            if (!ok)
                return false;
        }

        return path.Length == segments.Count;
    }

    private static bool Satisfies(RoutePatternParameterPart parameter, string value) =>
        parameter.ParameterPolicies.All(p => p.Content switch
        {
            "guid" => Guid.TryParse(value, out _),
            "int" => int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _),
            "long" => long.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _),
            _ => true,
        });
}
