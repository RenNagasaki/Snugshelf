using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Snugshelf.Core.Cleanup;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Das Vokabular des Bedingungsbaums hat eine Quelle: <see cref="CleanupConditions.Vocabulary"/>, ausgeliefert über
/// <c>GET /cleanup/rules/vocabulary</c>. Die WebUI-Tests rechnen mit <c>web/src/cleanup/testVocabulary.json</c>, die genau
/// dieser Antwort entsprechen muss, und der Bereich <c>cleanup</c> nennt außerhalb der Tests keine Felder selbst.
/// </summary>
public sealed class CleanupVocabularyWebTests
{
    private const string UpdateVariable = "SNUGSHELF_UPDATE_FIXTURES";

    private static readonly JsonSerializerOptions ApiJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string Fixture => Path.Combine(RepoPaths.Root, "web", "src", "cleanup", "testVocabulary.json");

    [Fact]
    public void Web_test_vocabulary_is_the_server_answer()
    {
        var expected = JsonSerializer.Serialize(CleanupConditions.Vocabulary, ApiJson) + "\n";
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
            File.WriteAllText(Fixture, expected);
        Assert.True(File.Exists(Fixture), $"{Fixture} fehlt, mit {UpdateVariable}=1 neu schreiben.");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(File.ReadAllText(Fixture))),
            $"{Fixture} weicht von CleanupConditions.Vocabulary ab, mit {UpdateVariable}=1 neu schreiben.");
    }

    [Fact]
    public void Facet_names_are_lists_of_item_facets()
    {
        var lists = typeof(Snugshelf.Metadata.Items.ItemFacets).GetProperties()
            .Where(p => p.PropertyType == typeof(IReadOnlyList<Snugshelf.Metadata.Items.FacetCount>))
            .Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name)).ToHashSet(StringComparer.Ordinal);
        var facets = CleanupConditions.Vocabulary.Fields.Where(f => f.Facet is not null).Select(f => f.Facet!).ToList();
        Assert.Equal(["genres", "tags", "collections"], facets);
        Assert.All(facets, facet => Assert.Contains(facet, lists));
    }

    /// <summary>
    /// Einzelne Felder mit eigener Regel (<c>diskFreePercent</c> bei <c>moveToTrash</c>) sind erlaubt, eine Tabelle nicht:
    /// ab drei verschiedenen Feldnamen in einer Datei gilt sie als kopiertes Vokabular. Feldnamen, die zugleich eine Wertart
    /// sind (<c>watchedBy</c>, <c>resolution</c>), zählen nicht, die Eingabe je Wertart steht im Editor.
    /// </summary>
    [Fact]
    public void Cleanup_area_keeps_no_copy_of_the_vocabulary_outside_tests()
    {
        var kinds = CleanupConditions.Vocabulary.Fields.Select(f => f.ValueKind).ToHashSet(StringComparer.Ordinal);
        var fields = CleanupConditions.Vocabulary.Fields.Select(f => f.Field).Where(f => !kinds.Contains(f)).ToArray();
        var offenders = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "web", "src", "cleanup"))
            .Where(f => f.EndsWith(".ts", StringComparison.Ordinal) || f.EndsWith(".tsx", StringComparison.Ordinal))
            .Where(f => !Path.GetFileName(f).Contains(".test.", StringComparison.Ordinal) && !Path.GetFileName(f).StartsWith("test", StringComparison.Ordinal))
            .Select(f => (File: Path.GetFileName(f), Text: File.ReadAllText(f)))
            .Select(f => (f.File, Named: fields.Where(field => f.Text.Contains($"'{field}'", StringComparison.Ordinal)).ToList()))
            .Where(f => f.Named.Count >= 3)
            .Select(f => $"{f.File}: {string.Join(", ", f.Named)}")
            .ToList();
        Assert.Empty(offenders);
    }
}
