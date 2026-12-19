using System.Text.Json;
using System.Text.RegularExpressions;
using Snugshelf.Core.Catalogue;

namespace Snugshelf.Core.Tests.Catalogue;

public sealed class CatalogueIdTests
{
    [Fact]
    public void Parses_and_formats_a_tmdb_id()
    {
        Assert.True(CatalogueId.TryParse("tmdb:603", out var id));

        Assert.Equal("tmdb", id.Provider);
        Assert.Equal("603", id.Key);
        Assert.Equal("tmdb:603", id.ToString());
        Assert.Equal(id, CatalogueId.Parse("tmdb:603"));
    }

    [Fact]
    public void Splits_at_the_first_colon()
    {
        var id = CatalogueId.Parse("a:b:c");

        Assert.Equal("a", id.Provider);
        Assert.Equal("b:c", id.Key);
        Assert.Equal("a:b:c", id.ToString());
    }

    [Fact]
    public void Accepts_the_longest_provider_and_key()
    {
        var value = new string('p', CatalogueId.MaxProviderLength) + ":" + new string('k', CatalogueId.MaxKeyLength);

        Assert.True(CatalogueId.TryParse(value, out var id));
        Assert.Equal(value, id.ToString());
    }

    public static TheoryData<string> Refused => new()
    {
        "",
        "tmdb",
        ":603",
        "tmdb:",
        "Tmdb:603",
        new string('p', CatalogueId.MaxProviderLength + 1) + ":603",
        "tmdb:" + new string('k', CatalogueId.MaxKeyLength + 1),
        "tmdb:a/b",
        "tmdb:a b",
        "-tmdb:603",
        "tm_db:603",
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void Refuses_malformed_ids(string value)
    {
        Assert.False(CatalogueId.TryParse(value, out var id));
        Assert.Equal(default, id);
        Assert.Throws<FormatException>(() => CatalogueId.Parse(value));
    }

    [Fact]
    public void Refuses_null()
    {
        Assert.False(CatalogueId.TryParse(null, out _));
    }

    [Theory]
    [InlineData("tmdb:603", true)]
    [InlineData("a:b:c", true)]
    [InlineData("Tmdb:603", false)]
    [InlineData("tmdb:a/b", false)]
    [InlineData("tmdb:a b", false)]
    public void Pattern_agrees_with_the_parser(string value, bool valid)
    {
        Assert.Equal(valid, Regex.IsMatch(value, CatalogueId.Pattern));
        Assert.Equal(valid, CatalogueId.TryParse(value, out _));
    }

    [Fact]
    public void Json_writes_and_reads_one_string()
    {
        var json = JsonSerializer.Serialize(new Holder(CatalogueId.Parse("tmdb:603"), null));

        Assert.Equal("""{"Id":"tmdb:603","Optional":null}""", json);
        Assert.Equal(CatalogueId.Parse("tmdb:603"), JsonSerializer.Deserialize<Holder>(json)!.Id);
    }

    [Fact]
    public void Json_refuses_a_malformed_string()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Holder>("""{"Id":"tmdb:a b"}"""));
    }

    [Theory]
    [InlineData("tmdb:603", CatalogueTitleCheck.Served)]
    [InlineData("tmdb:0603", CatalogueTitleCheck.Invalid)]
    [InlineData("tmdb:abc", CatalogueTitleCheck.Invalid)]
    [InlineData("tmdb:1234567890123", CatalogueTitleCheck.Invalid)]
    [InlineData("other:603", CatalogueTitleCheck.NotServed)]
    [InlineData("603", CatalogueTitleCheck.Invalid)]
    [InlineData(null, CatalogueTitleCheck.Invalid)]
    public void Title_check_tells_a_malformed_id_from_an_unserved_provider(string? value, CatalogueTitleCheck expected)
    {
        Assert.Equal(expected, TransitionalCatalogue.CheckTitle(value, out _));
    }

    private sealed record Holder(CatalogueId Id, CatalogueId? Optional);
}
