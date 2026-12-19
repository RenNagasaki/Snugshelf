using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Views.Catalogue;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Tests.Views.Resolution;

/// <summary>Catalogues, contexts, a data transform fake and JSON helpers for the resolver tests.</summary>
internal static class ResolverKit
{
    public static readonly IReadOnlyList<string> SemanticTypes =
    [
        .. BlockCatalogueV1.Catalogue.Definitions.Where(d => !d.IsPrimitive).Select(d => d.Type).Order(StringComparer.Ordinal),
    ];

    public static IEnumerable<string> AllBlockTypes => BlockCatalogueV1.Catalogue.Definitions.Select(d => d.Type);

    public static ClientCatalogueDocument ClientCatalogue(
        IEnumerable<string> blocks,
        IEnumerable<string>? engines = null,
        IEnumerable<string>? icons = null,
        bool webEngine = true,
        bool admin = false,
        string? storePolicy = null,
        IReadOnlyDictionary<string, int[]>? versions = null) =>
        new(
            new ClientCatalogueClient("test-client", "1.0.0", "web"),
            [1],
            [.. blocks.Distinct().Order(StringComparer.Ordinal).Select(t => new ClientCatalogueBlock(t, versions?.GetValueOrDefault(t) ?? [1]))],
            [.. (engines ?? []).Select(e => new ClientCatalogueEngine(e, 1, []))],
            [.. icons ?? ViewIcons.All],
            new ClientCatalogueCapabilities(["pointer"], webEngine, admin, storePolicy, ["de", "en"]));

    public static ClientCatalogueDocument PrimitiveOnly(bool webEngine = true, IEnumerable<string>? icons = null) =>
        ClientCatalogue(MandatoryPrimitives.Types, icons: icons, webEngine: webEngine);

    public static ClientCatalogueDocument Full(bool admin = true, string? storePolicy = null) =>
        ClientCatalogue(AllBlockTypes, ViewEngines.All.Select(e => e.Type), admin: admin, storePolicy: storePolicy);

    public static ResolveContext Context(ClientCatalogueDocument catalogue, bool userIsAdmin = false) =>
        new(catalogue, "test-hash", userIsAdmin, "de");

    public static ViewDocument Parse(string json) => ViewJson.Deserialize(json);

    /// <summary>A document of route <c>test</c> with the given sections and toolbar (JSON arrays without brackets).</summary>
    public static ViewDocument Document(string sections, string toolbar = "") =>
        Parse($$"""{ "format": 1, "route": "test", "lang": "de", "kind": "page", "redirect": null, "sections": [ {{sections}} ], "toolbar": [ {{toolbar}} ] }""");

    public static ViewDocument Resolve(ViewDocument document, ResolveContext context, IDocumentDataTransform? transform = null) =>
        ViewResolver.Resolve(document, context, transform ?? new CloningTransform());

    public static JsonObject Json(ViewDocument document) => JsonNode.Parse(ViewJson.Serialize(document))!.AsObject();

    public static JsonNode Json(Block block) => JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(block, ViewJson.Options))!;

    public static void AssertJson(string expected, JsonNode? actual)
    {
        var expectedNode = JsonNode.Parse(expected);
        Assert.True(
            JsonNode.DeepEquals(expectedNode, actual),
            $"Expected:{Environment.NewLine}{expectedNode?.ToJsonString()}{Environment.NewLine}Actual:{Environment.NewLine}{actual?.ToJsonString()}");
    }

    /// <summary>Every <c>(type, v)</c> pair in the JSON of a document or block.</summary>
    public static IReadOnlyList<(string Type, int V)> Pairs(JsonNode? node)
    {
        var pairs = new List<(string, int)>();
        Collect(node, pairs);
        return pairs;
    }

    private static void Collect(JsonNode? node, List<(string, int)> pairs)
    {
        switch (node)
        {
            case JsonObject o:
                if (o["type"] is JsonValue type && o["v"] is JsonValue v && v.TryGetValue<int>(out var version))
                    pairs.Add((type.GetValue<string>(), version));
                foreach (var (name, child) in o)
                {
                    if (name is not ("data" or "props"))
                        Collect(child, pairs);
                }

                break;
            case JsonArray a:
                foreach (var child in a)
                    Collect(child, pairs);
                break;
        }
    }
}

/// <summary>A transform that deep-clones the data as the seam demands and changes nothing else.</summary>
internal class CloningTransform : IDocumentDataTransform
{
    public List<SectionData> Calls { get; } = [];

    public SectionData Apply(SectionData data, ResolveContext context)
    {
        Calls.Add(data);
        return new SectionData
        {
            Model = data.Model,
            Items = data.Items is null ? null : new JsonArray([.. data.Items.Select(Entry)]),
            Item = data.Item is null ? null : (JsonObject)Entry(data.Item)!,
            Source = data.Source,
        };
    }

    protected virtual JsonNode? Entry(JsonNode? entry) => entry?.DeepClone();
}

/// <summary>Marks every entry with <c>"transformed": true</c>, so a test sees that the resolver used the returned data.</summary>
internal sealed class MarkingTransform : CloningTransform
{
    protected override JsonNode? Entry(JsonNode? entry)
    {
        var clone = entry?.DeepClone();
        if (clone is JsonObject o)
            o["transformed"] = true;
        return clone;
    }
}
