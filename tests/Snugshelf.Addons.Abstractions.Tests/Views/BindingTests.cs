using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.Abstractions.Tests.Views;

public sealed class BindingTests
{
    [Theory]
    [InlineData("id")]
    [InlineData("userState.watched")]
    [InlineData("a.b.c.d.e.f.g.h")]
    [InlineData("labels.runtime_2")]
    public void A_dot_path_of_up_to_8_word_segments_is_accepted(string path) =>
        Assert.Equal((path, path.Split('.').Length), (new BindingPath(path).Value, new BindingPath(path).Segments.Count));

    [Theory]
    [InlineData("a.b.c.d.e.f.g.h.i")]
    [InlineData("a-b")]
    [InlineData("")]
    [InlineData("a..b")]
    [InlineData(".a")]
    [InlineData("a.")]
    [InlineData("a b")]
    [InlineData("labels.ä")]
    [InlineData("items[0]")]
    public void Any_other_path_is_refused(string path)
    {
        Assert.Throws<ArgumentException>(() => new BindingPath(path));
        Assert.False(BindingPath.IsValid(path));
    }

    [Fact]
    public void A_binding_is_written_as_a_bind_object() =>
        Assert.Equal("""{"$bind":"view.progress"}""", JsonSerializer.Serialize<PropValue>(PropValue.Bind("view.progress"), ViewJson.Options));

    [Theory]
    [InlineData("""{"$bind":"a-b"}""")]
    [InlineData("""{"$bind":"a.b.c.d.e.f.g.h.i"}""")]
    [InlineData("""{"$bind":""}""")]
    [InlineData("""{"$bind":5}""")]
    [InlineData("""{"$bind":"a","fallback":"x"}""")]
    public void A_malformed_binding_is_refused_on_read(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<PropValue>(json, ViewJson.Options));

    [Theory]
    [InlineData("\"text\"")]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("""[{"key":"start","label":"Start","route":"library/1/start"}]""")]
    [InlineData("""{"value":"title","label":"Titel"}""")]
    public void A_literal_of_any_json_kind_round_trips(string json)
    {
        var value = JsonSerializer.Deserialize<PropValue>(json, ViewJson.Options);

        Assert.Equal((typeof(LiteralValue), json), (value!.GetType(), JsonSerializer.Serialize(value, ViewJson.Options)));
    }

    [Fact]
    public void A_literal_object_with_a_bind_member_is_refused() =>
        Assert.Throws<ArgumentException>(() => PropValue.Literal(new JsonObject { ["$bind"] = "id" }));

    [Fact]
    public void A_toggle_bind_is_a_plain_path() =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ViewAction>(
            """{"type":"toggle","bind":"user-state","on":{"type":"call","operation":"a","method":"PUT","url":"/api/v1/a"},"off":{"type":"call","operation":"a","method":"PUT","url":"/api/v1/a"}}""",
            ViewJson.Options));
}
