using System.Text.Json;
using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Tests.Items.Kinds;

/// <summary>The value type <see cref="ItemKind"/> (D165): name rule on parse, unchecked stored values, the JSON form.</summary>
public sealed class ItemKindTests
{
    private sealed record Holder(ItemKind Kind, ItemKind? Optional);

    [Theory]
    [InlineData("movie")]
    [InlineData("a-1")]
    [InlineData("0")]
    [InlineData("abcdefghijklmnopqrstuvwxyz012345")]
    public void Parse_accepts_names_of_the_rule(string name)
    {
        Assert.Equal(name, ItemKind.Parse(name).Value);
        Assert.True(ItemKind.TryParse(name, out var parsed));
        Assert.Equal(name, parsed.ToString());
    }

    [Theory]
    [InlineData("Movie")]
    [InlineData("")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456")]
    [InlineData("-a")]
    [InlineData("a_b")]
    [InlineData("a b")]
    [InlineData("filmé")]
    public void Parse_refuses_names_outside_the_rule(string name)
    {
        Assert.Throws<FormatException>(() => ItemKind.Parse(name));
        Assert.False(ItemKind.TryParse(name, out var parsed));
        Assert.Equal(default, parsed);
    }

    [Fact]
    public void TryParse_refuses_null()
    {
        Assert.False(ItemKind.TryParse(null, out _));
    }

    [Fact]
    public void FromStored_keeps_any_non_empty_value_unchecked()
    {
        var stored = ItemKind.FromStored("Movie");

        Assert.Equal("Movie", stored.Value);
        Assert.NotEqual(ItemKind.Parse("movie"), stored);
        Assert.Throws<ArgumentException>(() => ItemKind.FromStored(""));
    }

    [Fact]
    public void Equal_names_are_equal_values()
    {
        Assert.Equal(ItemKind.Parse("show"), ItemKind.FromStored("show"));
        Assert.Equal(ItemKind.Parse("show").GetHashCode(), ItemKind.FromStored("show").GetHashCode());
    }

    [Fact]
    public void Ordering_is_ordinal_by_name()
    {
        ItemKind[] kinds = [ItemKind.Parse("show"), ItemKind.Parse("clip"), ItemKind.Parse("movie"), ItemKind.Parse("episode")];

        Assert.Equal(["clip", "episode", "movie", "show"], kinds.Order().Select(k => k.Value));
    }

    [Fact]
    public void Json_writes_the_name_and_reads_any_string_back()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        var json = JsonSerializer.Serialize(new Holder(ItemKind.Parse("movie"), null), options);
        var back = JsonSerializer.Deserialize<Holder>("""{"kind":"Orphan-Kind","optional":"clip"}""", options);

        Assert.Equal("""{"kind":"movie","optional":null}""", json);
        Assert.Equal(new Holder(ItemKind.FromStored("Orphan-Kind"), ItemKind.Parse("clip")), back);
    }

    [Fact]
    public void Json_wins_over_a_global_enum_converter_and_works_as_dictionary_key()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        var counts = new Dictionary<ItemKind, int> { [ItemKind.Parse("episode")] = 3 };

        var json = JsonSerializer.Serialize(counts, options);

        Assert.Equal("""{"episode":3}""", json);
        Assert.Equal(counts, JsonSerializer.Deserialize<Dictionary<ItemKind, int>>(json, options));
    }

    [Theory]
    [InlineData("""{"kind":""}""")]
    [InlineData("""{"kind":3}""")]
    public void Json_refuses_an_empty_or_non_string_kind(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Holder>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }
}
