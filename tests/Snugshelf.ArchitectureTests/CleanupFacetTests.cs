using System.Text.Json;
using Snugshelf.Core.Cleanup;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// The facet fields of the condition tree (<see cref="CleanupConditions.Vocabulary"/>) are lists of <c>ItemFacets</c>.
/// The vocabulary is matched against the WebUI by <c>web/tests/backend-contract.test.ts</c> through
/// <c>WebContract/web-contract.json</c> (<see cref="WebContractTests"/>).
/// </summary>
public sealed class CleanupFacetTests
{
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
}
