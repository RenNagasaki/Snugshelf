using System.Text.Json.Nodes;

namespace Snugshelf.Addons.Abstractions.Views;

/// <summary>
/// The field props of VIEWS.md 4.5. <see cref="Name"/> is the key of the field's value in the form's <c>values</c> and
/// in the submitted body; texts are server texts; a <see cref="Secret"/> field is write-only.
/// </summary>
public sealed record FieldProps
{
    public required string Name { get; init => field = ActionValues.NonEmpty(value, nameof(Name)); }

    public string? Label { get; init; }

    public string? Help { get; init; }

    public bool? Required { get; init; }

    public decimal? Min { get; init; }

    public decimal? Max { get; init; }

    public int? MaxLength
    {
        get;
        init
        {
            if (value is not null)
                ArgumentOutOfRangeException.ThrowIfLessThan(value.Value, 1);
            field = value;
        }
    }

    public IReadOnlyList<FieldOption>? Options { get; init; }

    public bool? Secret { get; init; }

    /// <summary>The props in the order of VIEWS.md 4.5, absent members left out.</summary>
    public ValueMap ToProps()
    {
        var props = new List<KeyValuePair<string, PropValue>> { new("name", Name) };
        Add(props, "label", Label);
        Add(props, "help", Help);
        Add(props, "required", Required);
        Add(props, "min", Min);
        Add(props, "max", Max);
        Add(props, "maxLength", MaxLength);
        if (Options is not null)
            props.Add(new("options", new JsonArray([.. Options.Select(o => new JsonObject { ["value"] = o.Value, ["label"] = o.Label })])));
        Add(props, "secret", Secret);
        return new ValueMap(props);
    }

    private static void Add(List<KeyValuePair<string, PropValue>> props, string name, JsonNode? value)
    {
        if (value is not null)
            props.Add(new(name, value));
    }
}

/// <summary>One choice of a <c>select</c> or <c>multiSelect</c> field: the submitted value and its server text.</summary>
public sealed record FieldOption
{
    public required string Value { get; init => field = value ?? throw new ArgumentNullException(nameof(Value)); }

    public required string Label { get; init => field = value ?? throw new ArgumentNullException(nameof(Label)); }
}

/// <summary>
/// Builds form blocks (VIEWS.md 4.5): a <c>form</c> holds its fields as children, the current values keyed by field
/// name as the prop <c>values</c>, and its <see cref="SubmitAction"/> as the block action.
/// </summary>
public static class FormBlocks
{
    public const string FormType = "form";
    public const string ValuesProp = "values";

    /// <summary>A field block of <paramref name="type"/> (<c>textField</c>, <c>toggle</c>, <c>select</c>, ...) with the field props, then <paramref name="extra"/> props.</summary>
    /// <exception cref="ArgumentException"><paramref name="extra"/> repeats a field prop.</exception>
    public static Block Field(string type, FieldProps props, ValueMap? extra = null, int v = 1)
    {
        ArgumentNullException.ThrowIfNull(props);
        var map = props.ToProps();
        return new Block
        {
            Type = type,
            V = v,
            Props = extra is null ? map : new ValueMap(map.Concat(extra)),
        };
    }

    /// <summary>A <c>form</c> block over <paramref name="fields"/> with <paramref name="values"/> and <paramref name="submit"/>.</summary>
    public static Block Form(IReadOnlyList<Block> fields, JsonObject values, SubmitAction submit, int v = 1)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(submit);
        return new Block
        {
            Type = FormType,
            V = v,
            Props = ValueMap.Of((ValuesProp, values)),
            Children = fields,
            Action = submit,
        };
    }
}
