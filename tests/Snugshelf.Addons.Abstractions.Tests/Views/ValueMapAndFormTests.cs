using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.Abstractions.Tests.Views;

public sealed class ValueMapAndFormTests
{
    [Fact]
    public void A_repeated_name_is_refused() =>
        Assert.Throws<ArgumentException>(() => ValueMap.Of(("label", "a"), ("label", "b")));

    [Fact]
    public void A_null_value_is_refused() =>
        Assert.Throws<ArgumentException>(() => new ValueMap([new KeyValuePair<string, PropValue>("label", null!)]));

    [Fact]
    public void A_repeated_name_is_refused_on_read() =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ValueMap>("""{"a":1,"a":2}""", ViewJson.Options));

    [Fact]
    public void With_replaces_in_place_and_appends_and_without_removes()
    {
        var map = ValueMap.Of(("icon", "play"), ("label", "Play"));

        var changed = map.With("icon", "resume").With("style", "primary").Without("label");

        Assert.Equal(
            ("""{"icon":"play","label":"Play"}""", """{"icon":"resume","style":"primary"}"""),
            (JsonSerializer.Serialize(map, ViewJson.Options), JsonSerializer.Serialize(changed, ViewJson.Options)));
    }

    [Fact]
    public void Field_props_are_written_in_the_order_of_the_spec()
    {
        var field = FormBlocks.Field("select", new FieldProps
        {
            Name = "quality",
            Label = "Quality",
            Help = "Used for new requests",
            Required = true,
            Min = 0,
            Max = 2.5m,
            MaxLength = 20,
            Options = [new FieldOption { Value = "hd", Label = "HD" }, new FieldOption { Value = "uhd", Label = "4K" }],
            Secret = false,
        });

        Assert.Equal(
            """{"type":"select","v":1,"props":{"name":"quality","label":"Quality","help":"Used for new requests","required":true,"min":0,"max":2.5,"maxLength":20,"options":[{"value":"hd","label":"HD"},{"value":"uhd","label":"4K"}],"secret":false}}""",
            JsonSerializer.Serialize(field, ViewJson.Options));
    }

    [Fact]
    public void A_field_leaves_out_absent_props_and_appends_extra_ones()
    {
        var field = FormBlocks.Field("textField", new FieldProps { Name = "note" }, ValueMap.Of(("multiline", true)), v: 2);

        Assert.Equal("""{"type":"textField","v":2,"props":{"name":"note","multiline":true}}""", JsonSerializer.Serialize(field, ViewJson.Options));
    }

    [Fact]
    public void An_extra_prop_may_not_repeat_a_field_prop() =>
        Assert.Throws<ArgumentException>(() => FormBlocks.Field("textField", new FieldProps { Name = "note" }, ValueMap.Of(("name", "other"))));

    [Fact]
    public void A_max_length_below_1_is_refused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new FieldProps { Name = "note", MaxLength = 0 });

    [Fact]
    public void A_form_holds_fields_as_children_values_as_prop_and_submit_as_action()
    {
        var form = FormBlocks.Form(
            [FormBlocks.Field("toggle", new FieldProps { Name = "autoplay", Label = "Autoplay" })],
            new JsonObject { ["autoplay"] = true },
            new SubmitAction { Operation = "updateOwnUser", Method = "PATCH", Url = "/api/v1/users/me" });

        Assert.Equal(
            """{"type":"form","v":1,"props":{"values":{"autoplay":true}},"children":[{"type":"toggle","v":1,"props":{"name":"autoplay","label":"Autoplay"}}],"action":{"type":"submit","operation":"updateOwnUser","method":"PATCH","url":"/api/v1/users/me"}}""",
            JsonSerializer.Serialize(form, ViewJson.Options));
    }
}
