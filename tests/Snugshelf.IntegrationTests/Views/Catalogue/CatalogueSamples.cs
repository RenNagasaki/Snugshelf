using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Snugshelf.Server.Views.Catalogue;

namespace Snugshelf.IntegrationTests.Views.Catalogue;

/// <summary>Catalogue bodies for the catalogue tests and the request that registers one.</summary>
internal static class CatalogueSamples
{
    public const string Path = "/api/v1/clients/catalogues";

    /// <summary>Every mandatory primitive in version 1, <paramref name="extraBlocks"/> more blocks and <paramref name="engines"/> engines.</summary>
    public static JsonObject Sample(int extraBlocks = 0, int engines = 0, string platform = "tvos", bool primitives = true, bool reversed = false)
    {
        var types = (primitives ? MandatoryPrimitives.Types : []).Concat(Enumerable.Range(0, extraBlocks).Select(i => $"extra{i}")).ToList();
        if (reversed)
            types.Reverse();
        var blocks = new JsonArray([.. types.Select(type => (JsonNode)new JsonObject { ["type"] = type, ["v"] = new JsonArray(1) })]);
        var engineArray = new JsonArray([.. Enumerable.Range(0, engines).Select(i => (JsonNode)new JsonObject { ["type"] = $"engine{i}", ["v"] = 1 })]);
        return new JsonObject
        {
            ["client"] = new JsonObject { ["name"] = "snugshelf-apple", ["version"] = "1.0.0", ["platform"] = platform },
            ["formats"] = new JsonArray(1),
            ["blocks"] = blocks,
            ["engines"] = engineArray,
            ["icons"] = reversed ? new JsonArray("search", "play") : new JsonArray("play", "search"),
            ["capabilities"] = new JsonObject
            {
                ["input"] = new JsonArray("focus"),
                ["webEngine"] = false,
                ["admin"] = false,
                ["storePolicy"] = "apple",
                ["languages"] = new JsonArray("de", "en"),
            },
        };
    }

    public static byte[] Bytes(JsonNode body) => Encoding.UTF8.GetBytes(body.ToJsonString());

    /// <summary><paramref name="body"/> padded with trailing spaces to exactly <paramref name="bytes"/> bytes.</summary>
    public static byte[] Padded(JsonNode body, int bytes)
    {
        var json = Bytes(body);
        Assert.True(json.Length <= bytes);
        return [.. json, .. Enumerable.Repeat((byte)' ', bytes - json.Length)];
    }

    public static HttpRequestMessage Register(byte[] body, AuthenticationHeaderValue? auth, string? catalogueHeader = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Path) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = auth;
        if (catalogueHeader is not null)
            request.Headers.Add(ClientCatalogueContext.HeaderName, catalogueHeader);
        return request;
    }

    /// <summary>The accepted form of <paramref name="body"/> as the endpoint would store it.</summary>
    public static ClientCatalogueReadResult.Accepted Accepted(JsonNode body) =>
        Assert.IsType<ClientCatalogueReadResult.Accepted>(ClientCatalogueReader.Read(Bytes(body), new ViewFormats()));
}
