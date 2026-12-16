using System.Text.Json.Nodes;

namespace Snugshelf.IntegrationTests.Views.Routes.Other;

/// <summary>Reading view documents in the T11 route tests.</summary>
internal static class OtherJson
{
    public static JsonObject Section(JsonObject document, string id) =>
        document["sections"]!.AsArray().OfType<JsonObject>().Single(s => s["id"]!.GetValue<string>() == id);

    public static IReadOnlyList<string> SectionIds(JsonObject document) =>
        [.. document["sections"]!.AsArray().OfType<JsonObject>().Select(s => s["id"]!.GetValue<string>())];

    /// <summary>Every block below <paramref name="node"/> (children, item templates, the node itself), depth first.</summary>
    public static IEnumerable<JsonObject> Blocks(JsonNode? node)
    {
        if (node is not JsonObject block)
            yield break;
        if (block["type"] is not null)
            yield return block;
        foreach (var child in block["children"] as JsonArray ?? [])
        {
            foreach (var inner in Blocks(child))
                yield return inner;
        }
        foreach (var inner in Blocks(block["item"]))
            yield return inner;
        foreach (var inner in Blocks(block["block"]))
            yield return inner;
    }

    public static IEnumerable<JsonObject> AllBlocks(JsonObject document) =>
        document["sections"]!.AsArray().OfType<JsonObject>().SelectMany(s => Blocks(s["block"]).Concat(Blocks(s["empty"])));

    /// <summary>The block whose props <c>label</c> or <c>a11y.label</c> is <paramref name="label"/>.</summary>
    public static JsonObject Labelled(JsonObject document, string label) =>
        AllBlocks(document).First(b => b["props"]?["label"]?.ToString() == label || b["a11y"]?["label"]?.ToString() == label);

    public static IEnumerable<JsonObject> Actions(JsonObject document, string type) =>
        AllBlocks(document).Select(b => b["action"]).OfType<JsonObject>().Where(a => a["type"]!.GetValue<string>() == type);

    public static string Text(JsonNode? node) => node!.GetValue<string>();
}
