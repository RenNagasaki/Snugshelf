using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Server.Views.Engine.Blocks;

/// <summary>
/// The <c>source</c> of a data section (VIEWS.md 4.4): the public operation and its URL with every parameter set. The
/// runtime guard removes a section whose operation is not a <c>GET</c> of this server with a matching path.
/// </summary>
public static class SourceLink
{
    public const string Prefix = "/api/v1/";

    /// <summary>
    /// <paramref name="url"/> is the operation's path below <c>/api/v1/</c> with its query (<c>items?libraryId=...</c>) or
    /// the full <c>/api/v1/...</c> URL; <paramref name="next"/> the cursor URL of the next page, if any.
    /// </summary>
    public static DataSource For(string operationId, string url, string? next = null) =>
        new() { Operation = operationId, Url = Api(url), Next = next is null ? null : Api(next) };

    /// <summary>A URL below <c>/api/v1/</c>; a value that already starts with it stays.</summary>
    public static string Api(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        return url.StartsWith(Prefix, StringComparison.Ordinal) ? url : Prefix + url.TrimStart('/');
    }

    /// <summary><c>name=value</c> pairs as a query string, values escaped, <c>null</c> values left out (no leading <c>?</c>).</summary>
    public static string Query(params ReadOnlySpan<(string Name, object? Value)> pairs)
    {
        var parts = new List<string>(pairs.Length);
        foreach (var (name, value) in pairs)
        {
            if (value is null)
                continue;
            var text = value switch
            {
                bool b => b ? "true" : "false",
                IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
                _ => value.ToString() ?? string.Empty,
            };
            parts.Add(Uri.EscapeDataString(name) + "=" + Uri.EscapeDataString(text));
        }

        return string.Join('&', parts);
    }

    /// <summary><paramref name="path"/> with <paramref name="query"/> appended when it is not empty.</summary>
    public static string WithQuery(string path, string query) => query.Length == 0 ? path : path + "?" + query;
}
