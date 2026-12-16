using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Snugshelf.IntegrationTests.Views.Catalogue;
using Snugshelf.Server.Views.Catalogue;

namespace Snugshelf.IntegrationTests.Views.Enrichment;

/// <summary>Raw requests with or without the <c>Snugshelf-Catalogue</c> header and catalogue registration for the enrichment tests.</summary>
internal static class EnrichmentRequests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Registers a catalogue with the given policy and admin capability and returns its hash.</summary>
    public static async Task<string> RegisterAsync(HttpClient client, AuthenticationHeaderValue auth, string? storePolicy, bool admin = false, string platform = "tvos")
    {
        var body = CatalogueSamples.Sample(platform: platform);
        body["capabilities"]!["storePolicy"] = storePolicy;
        body["capabilities"]!["admin"] = admin;
        using var response = await client.SendAsync(CatalogueSamples.Register(CatalogueSamples.Bytes(body), auth), Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, text);
        return JsonNode.Parse(text)!["hash"]!.GetValue<string>();
    }

    public static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string url, AuthenticationHeaderValue? auth, string? catalogue = null, string? language = null,
        EntityTagHeaderValue? ifNoneMatch = null, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, url.StartsWith("/api/v1", StringComparison.Ordinal) ? url : "/api/v1" + url) { Content = content };
        request.Headers.Authorization = auth;
        if (catalogue is not null)
            request.Headers.Add(ClientCatalogueContext.HeaderName, catalogue);
        if (language is not null)
            request.Headers.AcceptLanguage.ParseAdd(language);
        if (ifNoneMatch is not null)
            request.Headers.IfNoneMatch.Add(ifNoneMatch);
        return await client.SendAsync(request, Ct);
    }

    public static async Task<JsonNode> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    /// <summary>Every <c>labels</c> text anywhere in <paramref name="node"/>.</summary>
    public static IEnumerable<string> Labels(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(p => p.Key == "labels" && p.Value is JsonObject labels
            ? labels.Select(l => l.Value!.GetValue<string>())
            : Labels(p.Value)),
        JsonArray a => a.SelectMany(Labels),
        _ => [],
    };

    /// <summary>Whether a <c>labels</c> or <c>view</c> property appears anywhere in <paramref name="node"/>.</summary>
    public static bool Enriched(JsonNode? node) => node switch
    {
        JsonObject o => o.Any(p => p.Key is "labels" or "view" || Enriched(p.Value)),
        JsonArray a => a.Any(Enriched),
        _ => false,
    };
}
