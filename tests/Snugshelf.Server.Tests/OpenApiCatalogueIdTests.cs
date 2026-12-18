using System.Text.Json;
using Snugshelf.Core.Catalogue;

namespace Snugshelf.Server.Tests;

public sealed class OpenApiCatalogueIdTests : IClassFixture<SnugshelfFactory>
{
    private readonly SnugshelfFactory _factory;

    public OpenApiCatalogueIdTests(SnugshelfFactory factory) => _factory = factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CatalogueId_is_one_string_component_with_pattern_and_example()
    {
        using var doc = await DocumentAsync();

        var schema = doc.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("CatalogueId");

        Assert.Equal("string", schema.GetProperty("type").GetString());
        Assert.Equal(CatalogueId.Pattern, schema.GetProperty("pattern").GetString());
        Assert.Equal("tmdb:603", schema.GetProperty("examples")[0].GetString());
        Assert.False(schema.TryGetProperty("properties", out _));
    }

    [Fact]
    public async Task Output_dtos_reference_the_component_and_input_dtos_keep_a_string()
    {
        using var doc = await DocumentAsync();
        var schemas = doc.RootElement.GetProperty("components").GetProperty("schemas");

        foreach (var output in new[] { "DiscoverEntry", "DiscoverTitleView", "DiscoverDetailsView", "RequestView", "RecommendationView" })
            Assert.Contains("#/components/schemas/CatalogueId", schemas.GetProperty(output).GetProperty("properties").GetProperty("catalogueId").GetRawText(), StringComparison.Ordinal);
        foreach (var input in new[] { "WishRequest", "RequestCreate", "RecommendationInput" })
            Assert.DoesNotContain("CatalogueId", schemas.GetProperty(input).GetProperty("properties").GetProperty("catalogueId").GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Title_routes_carry_the_catalogueId_parameter()
    {
        using var doc = await DocumentAsync();
        var paths = doc.RootElement.GetProperty("paths");

        Assert.True(paths.TryGetProperty("/api/v1/discover/{kind}/{catalogueId}", out _));
        Assert.True(paths.TryGetProperty("/api/v1/discover/{kind}/{catalogueId}/details", out _));
        Assert.True(paths.TryGetProperty("/api/v1/discover/watchlist/{kind}/{catalogueId}", out _));
        Assert.False(paths.TryGetProperty("/api/v1/discover/{kind}/{tmdbId}", out _));
    }

    private async Task<JsonDocument> DocumentAsync()
    {
        using var client = _factory.CreateClient();
        return JsonDocument.Parse(await client.GetStringAsync("/api/v1/openapi.json", Ct));
    }
}
