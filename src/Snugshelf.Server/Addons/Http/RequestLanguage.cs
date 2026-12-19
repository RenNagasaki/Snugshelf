using Microsoft.Net.Http.Headers;

namespace Snugshelf.Server.Addons.Http;

/// <summary>The request language the server knows (the WebUI locales), from <c>Accept-Language</c> by quality.</summary>
public static class RequestLanguage
{
    public const string Default = "en";

    public static IReadOnlyList<string> Known { get; } = ["en", "de"];

    public static string From(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return From(request.Headers.AcceptLanguage.ToString());
    }

    public static string From(string? acceptLanguage)
    {
        if (string.IsNullOrWhiteSpace(acceptLanguage)
            || !StringWithQualityHeaderValue.TryParseList(acceptLanguage.Split(','), out var values))
            return Default;
        foreach (var value in values.Where(v => v.Quality is not 0).OrderByDescending(v => v.Quality ?? 1))
        {
            var primary = value.Value.ToString().Split('-')[0].ToLowerInvariant();
            if (Known.Contains(primary))
                return primary;
        }
        return Default;
    }
}
