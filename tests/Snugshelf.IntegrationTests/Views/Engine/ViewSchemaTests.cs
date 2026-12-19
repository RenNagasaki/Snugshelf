using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Views.Root;

namespace Snugshelf.IntegrationTests.Views.Engine;

/// <summary>
/// The exported document model (VIEWS.md 7.2, plan T8): every example of VIEWS.md 8.4 (copied into views-8.4-examples.json) and the served documents and
/// sections validate against <c>ViewDocument</c>/<c>ViewSection</c> of the running host's OpenAPI document, and the
/// schema rejects what the model forbids. Both providers.
/// </summary>
public sealed class ViewSchemaTests(PostgresFixture postgres)
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Snugshelf.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Snugshelf.slnx not found above the test output.");
    }

    /// <summary>
    /// The JSON examples of VIEWS.md 8.4, copied verbatim into <c>views-8.4-examples.json</c> (no .NET test reads docs/,
    /// <c>tools/verify/backend-reads.test.mjs</c>); copy them again when the examples change.
    /// </summary>
    private static List<JsonObject> Examples() =>
        [.. JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "tests", "Snugshelf.IntegrationTests", "Views", "Engine", "views-8.4-examples.json")))!
            .AsArray().Select(e => e!.AsObject())];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_examples_and_served_documents_validate_against_the_exported_schema(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var schema = new SchemaCheck(scene.Kit.OpenApi);

        var examples = Examples();
        Assert.Equal(6, examples.Count);
        foreach (var example in examples)
            Assert.Empty(schema.Validate(example, "ViewDocument"));

        foreach (var catalogue in Enum.GetValues<KitCatalogue>())
        {
            foreach (var route in new[] { RootViewRoute.Route, $"item/{scene.Arrival.Id}", $"library/{scene.MoviesId}" })
                Assert.Empty(schema.Validate(await scene.Kit.GetAsync(route, catalogue, scene.User), "ViewDocument"));
            Assert.Empty(schema.Validate(await scene.Kit.GetAsync($"item/{scene.Arrival.Id}", catalogue, scene.User, section: "header"), "ViewSection"));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_schema_rejects_unknown_action_types_bad_bindings_and_missing_required_fields(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var schema = new SchemaCheck(scene.Kit.OpenApi);
        var example = Examples()[0];

        JsonObject With(Action<JsonObject> change)
        {
            var copy = example.DeepClone().AsObject();
            change(copy);
            return copy;
        }

        void Rejects(Action<JsonObject> change, string location)
        {
            var errors = schema.Validate(With(change), "ViewDocument");
            Assert.True(errors.Count > 0 && errors.All(e => e.StartsWith(location, StringComparison.Ordinal)),
                $"expected errors at {location}: {string.Join(" | ", errors)}");
        }

        Rejects(d => d["toolbar"]![0]!["action"]!["type"] = "launch", "$.toolbar[0].action");
        Rejects(d => d["toolbar"]![0]!["action"]!.AsObject().Remove("route"), "$.toolbar[0].action");
        Rejects(d => d["sections"]![0]!["block"]!["item"]!["action"]!["route"] = new JsonObject { ["$bind"] = "view..route" }, "$.sections[0].block.item");
        Rejects(d => d["sections"]![0]!["block"]!["item"]!["action"]!["route"]!["extra"] = 1, "$.sections[0].block.item");
        Rejects(d => d["sections"]![0]!.AsObject().Remove("block"), "$.sections[0]");
        Rejects(d => d["kind"] = "popup", "$.kind");
        Rejects(d => d["sections"]![0]!["data"]!["items"] = new JsonArray(1), "$.sections[0].data");
        Assert.Empty(schema.Validate(With(d => d["toolbar"]![0]!["props"]!["label"] = new JsonArray(1, "two")), "ViewDocument"));
    }
}
