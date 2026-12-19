using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Snugshelf.IntegrationTests.Views;

/// <summary>
/// Checks JSON against a component schema of an OpenAPI 3.1 document: the keywords the exported document model uses
/// (<c>$ref</c>, <c>type</c> with <c>null</c>, <c>properties</c>, <c>required</c>, <c>additionalProperties</c>,
/// <c>items</c>, <c>oneOf</c> (exactly one), <c>anyOf</c>, <c>allOf</c>, <c>not</c>, <c>enum</c>, <c>pattern</c>).
/// Other keywords are ignored. Returns every failure with its JSON path.
/// </summary>
internal sealed class SchemaCheck(JsonObject openApi)
{
    private readonly JsonObject _schemas = openApi["components"]!["schemas"]!.AsObject();

    public IReadOnlyList<string> Validate(JsonNode? value, string schemaName)
    {
        var errors = new List<string>();
        Check(value, new JsonObject { ["$ref"] = "#/components/schemas/" + schemaName }, "$", errors, 0);
        return errors;
    }

    private void Check(JsonNode? value, JsonNode? schemaNode, string path, List<string> errors, int depth)
    {
        if (depth > 64)
        {
            errors.Add($"{path}: schema nesting too deep");
            return;
        }
        if (schemaNode is not JsonObject schema)
            return;
        if (schema["$ref"]?.GetValue<string>() is { } reference)
        {
            var name = reference[(reference.LastIndexOf('/') + 1)..];
            if (_schemas[name] is not { } target)
                errors.Add($"{path}: unknown schema {name}");
            else
                Check(value, target, path, errors, depth + 1);
        }
        if (schema["type"] is { } type && !TypeMatches(value, type))
        {
            errors.Add($"{path}: {Kind(value)} is not {type.ToJsonString()}");
            return;
        }
        if (schema["enum"] is JsonArray allowed && !allowed.Any(a => JsonNode.DeepEquals(a, value)))
            errors.Add($"{path}: {value?.ToJsonString() ?? "null"} not in {allowed.ToJsonString()}");
        if (schema["pattern"]?.GetValue<string>() is { } pattern && value is JsonValue text && text.GetValueKind() == JsonValueKind.String
            && !Regex.IsMatch(text.GetValue<string>(), pattern, RegexOptions.CultureInvariant))
            errors.Add($"{path}: '{text.GetValue<string>()}' does not match {pattern}");

        if (value is JsonObject obj)
            CheckObject(obj, schema, path, errors, depth);
        if (value is JsonArray array && schema["items"] is { } items)
        {
            for (var i = 0; i < array.Count; i++)
                Check(array[i], items, $"{path}[{i}]", errors, depth + 1);
        }

        if (schema["allOf"] is JsonArray all)
        {
            foreach (var part in all)
                Check(value, part, path, errors, depth + 1);
        }
        if (schema["anyOf"] is JsonArray any && !any.Any(part => Passes(value, part, path, depth)))
            errors.Add($"{path}: matches none of anyOf");
        if (schema["oneOf"] is JsonArray one)
        {
            var matches = one.Count(part => Passes(value, part, path, depth));
            if (matches != 1)
                errors.Add($"{path}: matches {matches} of oneOf, expected exactly 1 ({value?.ToJsonString()[..Math.Min(120, value.ToJsonString().Length)]})");
        }
        if (schema["not"] is { } not && Passes(value, not, path, depth))
            errors.Add($"{path}: matches the schema under not");
    }

    private void CheckObject(JsonObject obj, JsonObject schema, string path, List<string> errors, int depth)
    {
        var properties = schema["properties"] as JsonObject;
        foreach (var required in (schema["required"] as JsonArray ?? []).Select(r => r!.GetValue<string>()))
        {
            if (!obj.ContainsKey(required))
                errors.Add($"{path}: missing required {required}");
        }
        foreach (var (name, member) in obj)
        {
            if (properties?[name] is { } property)
                Check(member, property, $"{path}.{name}", errors, depth + 1);
            else if (schema["additionalProperties"] is JsonValue flag && flag.GetValueKind() == JsonValueKind.False)
                errors.Add($"{path}: property {name} is not allowed");
            else if (schema["additionalProperties"] is JsonObject additional)
                Check(member, additional, $"{path}.{name}", errors, depth + 1);
        }
    }

    private bool Passes(JsonNode? value, JsonNode? schema, string path, int depth)
    {
        var errors = new List<string>();
        Check(value, schema, path, errors, depth + 1);
        return errors.Count == 0;
    }

    private static bool TypeMatches(JsonNode? value, JsonNode type) =>
        type is JsonArray types ? types.Any(t => One(value, t!.GetValue<string>())) : One(value, type.GetValue<string>());

    private static bool One(JsonNode? value, string type) => type switch
    {
        "null" => value is null,
        "object" => value is JsonObject,
        "array" => value is JsonArray,
        "string" => value is JsonValue v && v.GetValueKind() == JsonValueKind.String,
        "boolean" => value is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
        "number" => value is JsonValue v && v.GetValueKind() == JsonValueKind.Number,
        "integer" => value is JsonValue v && v.GetValueKind() == JsonValueKind.Number
            && decimal.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d == decimal.Truncate(d),
        _ => false,
    };

    private static string Kind(JsonNode? value) => value switch
    {
        null => "null",
        JsonObject => "object",
        JsonArray => "array",
        _ => ((JsonValue)value).GetValueKind().ToString().ToLowerInvariant(),
    };
}
