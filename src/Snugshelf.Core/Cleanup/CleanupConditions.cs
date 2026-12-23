using System.Text.Json;
using System.Text.Json.Serialization;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Problems;

namespace Snugshelf.Core.Cleanup;

/// <summary>
/// Ein Knoten des Bedingungsbaums einer Regel (DELETION_RULES §Bedingungen, gespeichert in <c>CleanupRule.Conditions</c>):
/// entweder eine Gruppe (<see cref="Group"/> = <c>and</c>/<c>or</c> mit <see cref="Children"/>) oder eine Bedingung
/// (<see cref="Field"/>, <see cref="Op"/>, <see cref="Value"/>). Ein leerer Baum (<c>{}</c>) trifft nichts.
/// Prüfung nur über <see cref="CleanupConditions.Validate"/>, Auswertung in <c>m4-rules</c>.
/// </summary>
public sealed record CleanupConditionNode(
    string? Group = null,
    IReadOnlyList<CleanupConditionNode>? Children = null,
    string? Field = null,
    string? Op = null,
    JsonElement? Value = null)
{
    [JsonIgnore]
    public bool IsGroup => Group is not null;
}

/// <summary>Werte des Bedingungsbaums (Tabelle DELETION_RULES §Bedingungen).</summary>
public static class CleanupConditionFields
{
    public const string AddedDaysAgo = "addedDaysAgo";
    public const string LastPlayedDaysAgo = "lastPlayedDaysAgo";
    public const string WatchedBy = "watchedBy";
    public const string WatchedDaysAgo = "watchedDaysAgo";
    public const string PlayCount = "playCount";
    public const string Rating = "rating";
    public const string UserRating = "userRating";
    public const string ReleaseYear = "releaseYear";
    public const string Resolution = "resolution";
    public const string SizeGb = "sizeGb";
    public const string HasNewerVersion = "hasNewerVersion";
    public const string DiskFreePercent = "diskFreePercent";
    public const string Genre = "genre";
    public const string Tag = "tag";
    public const string Collection = "collection";
    /// <summary>Whether the owning media manager monitors the item; the field name stays <c>inArrMonitored</c> until the arr addon registers it.</summary>
    public const string ManagerMonitored = "inArrMonitored";

    /// <summary>Felder, die Historie auswerten: scharf erst nach <c>HistoryBaselineAt</c> (D19).</summary>
    public static readonly IReadOnlySet<string> History = new HashSet<string>(StringComparer.Ordinal)
    {
        LastPlayedDaysAgo, WatchedBy, WatchedDaysAgo, PlayCount,
    };

    /// <summary>Felder, die sich auf eine einzelne Version beziehen (Scope <c>MediaVersion</c>).</summary>
    public static readonly IReadOnlySet<string> Version = new HashSet<string>(StringComparer.Ordinal)
    {
        Resolution, SizeGb, HasNewerVersion,
    };
}

/// <summary>Operatoren und feste Werte.</summary>
public static class CleanupConditionOps
{
    public const string Greater = ">";
    public const string Less = "<";
    public const string Equal = "=";
    public const string Never = "never";
    public const string In = "in";
    public const string NotIn = "notIn";

    public const string And = "and";
    public const string Or = "or";

    public static readonly IReadOnlySet<string> WatchedByValues = new HashSet<string>(StringComparer.Ordinal) { "allUsers", "anyUser", "noUser" };

    public static readonly IReadOnlySet<string> Resolutions = new HashSet<string>(StringComparer.Ordinal) { "2160p", "1080p", "720p", "480p", "sd" };
}

/// <summary>
/// Ergebnis von <see cref="CleanupConditions.Validate"/>: <see cref="Path"/> zeigt auf den fehlerhaften Knoten (z. B. <c>children[1].value</c>);
/// <see cref="Text"/> is the server text of the failed check (D173).
/// </summary>
public sealed record CleanupConditionError(string Path, string Message, ProblemText? Text = null);

/// <summary>Ein Feld im Vokabular. <see cref="ValueKind"/>: <c>number</c>, <c>bool</c>, <c>watchedBy</c>, <c>resolution</c>, <c>stringList</c>.</summary>
/// <param name="History">Wertet Historie aus, scharf erst nach <c>HistoryBaselineAt</c> (D19).</param>
/// <param name="VersionOnly">Bezieht sich auf eine einzelne Version.</param>
/// <param name="TopLevelOnly">Operatoren, die nur auf der obersten <c>and</c>-Ebene stehen dürfen.</param>
/// <param name="Scopes">Erlaubte Scopes, <c>null</c> = jeder.</param>
/// <param name="Facet">Name der Liste in <c>GET /items/facets</c> mit den bekannten Werten (<c>genres</c>, <c>tags</c>, <c>collections</c>), sonst <c>null</c>.</param>
public sealed record CleanupFieldVocabulary(
    string Field,
    IReadOnlyList<string> Ops,
    string ValueKind,
    bool History,
    bool VersionOnly,
    IReadOnlyList<string> TopLevelOnly,
    IReadOnlyList<CleanupScope>? Scopes,
    string? Facet);

/// <summary>Grenzen des Baums (<see cref="CleanupConditions.Validate"/>). Zahlen liegen zwischen 0 und <see cref="MaxNumber"/>.</summary>
public sealed record CleanupTreeLimits(int MaxDepth, int MaxNodes, int MaxListValues, int MaxStringLength, int MaxNumber);

/// <summary>Felder, feste Werte (<c>watchedBy</c> mit <c>op "="</c>, Auflösungen) und Grenzen des Bedingungsbaums.</summary>
public sealed record CleanupVocabulary(
    IReadOnlyList<CleanupFieldVocabulary> Fields,
    IReadOnlyList<string> WatchedByValues,
    IReadOnlyList<string> Resolutions,
    CleanupTreeLimits Limits);

public static class CleanupConditions
{
    public const int MaxDepth = 5;
    public const int MaxNodes = 100;
    public const int MaxListValues = 100;
    public const int MaxStringLength = 200;
    public const int MaxNumber = 1_000_000;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private enum ValueKind { Number, Bool, WatchedBy, Resolution, StringList, None }

    /// <param name="TopLevelOnly">Operatoren, die nur auf der obersten <c>and</c>-Ebene stehen dürfen (Review M-3: sonst umgeht ein <c>or</c>-Zweig sie).</param>
    /// <param name="Scopes"><c>null</c> = jeder Scope.</param>
    /// <param name="Facet">Liste in <c>GET /items/facets</c> mit den bekannten Werten (Vorschläge im Editor).</param>
    private sealed record FieldSpec(IReadOnlySet<string> Ops, ValueKind Kind, IReadOnlySet<string>? TopLevelOnly = null, IReadOnlyList<CleanupScope>? Scopes = null, string? Facet = null);

    private static readonly IReadOnlyDictionary<string, FieldSpec> Specs = new Dictionary<string, FieldSpec>(StringComparer.Ordinal)
    {
        [CleanupConditionFields.AddedDaysAgo] = new(Set(">", "<"), ValueKind.Number),
        [CleanupConditionFields.LastPlayedDaysAgo] = new(Set(">", "<", "never"), ValueKind.Number),
        [CleanupConditionFields.WatchedBy] = new(Set("="), ValueKind.WatchedBy),
        [CleanupConditionFields.WatchedDaysAgo] = new(Set(">"), ValueKind.Number),
        [CleanupConditionFields.PlayCount] = new(Set("=", "<", ">"), ValueKind.Number),
        [CleanupConditionFields.Rating] = new(Set("<", ">"), ValueKind.Number),
        [CleanupConditionFields.UserRating] = new(Set("<", ">"), ValueKind.Number),
        [CleanupConditionFields.ReleaseYear] = new(Set("<", ">"), ValueKind.Number),
        [CleanupConditionFields.Resolution] = new(Set("=", ">"), ValueKind.Resolution),
        [CleanupConditionFields.SizeGb] = new(Set(">", "<"), ValueKind.Number),
        [CleanupConditionFields.HasNewerVersion] = new(Set("="), ValueKind.Bool, Scopes: [CleanupScope.MediaVersion]),
        [CleanupConditionFields.DiskFreePercent] = new(Set("<"), ValueKind.Number, TopLevelOnly: Set("<")),
        [CleanupConditionFields.Genre] = new(Set("in", "notIn"), ValueKind.StringList, Facet: "genres"),
        [CleanupConditionFields.Tag] = new(Set("in", "notIn"), ValueKind.StringList, TopLevelOnly: Set("notIn"), Facet: "tags"),
        [CleanupConditionFields.Collection] = new(Set("in", "notIn"), ValueKind.StringList, TopLevelOnly: Set("notIn"), Facet: "collections"),
        [CleanupConditionFields.ManagerMonitored] = new(Set("="), ValueKind.Bool),
    };

    /// <summary>Darf <paramref name="field"/> mit <paramref name="op"/> nur auf der obersten <c>and</c>-Ebene stehen?</summary>
    public static bool IsTopLevelOnly(string? field, string? op) =>
        field is not null && op is not null && Specs.TryGetValue(field, out var spec) && spec.TopLevelOnly?.Contains(op) == true;

    /// <summary>Ist <paramref name="field"/> unter <paramref name="scope"/> erlaubt (<c>hasNewerVersion</c> nur bei <c>MediaVersion</c>)?</summary>
    public static bool AllowedIn(string? field, CleanupScope scope) =>
        field is null || !Specs.TryGetValue(field, out var spec) || spec.Scopes is null || spec.Scopes.Contains(scope);

    /// <summary>Vokabular des Baums für Clients (<c>GET /cleanup/rules/vocabulary</c>), gebaut aus derselben Tabelle wie <see cref="Validate"/>.</summary>
    public static CleanupVocabulary Vocabulary { get; } = new(
        [.. Specs.Select(entry => new CleanupFieldVocabulary(
            entry.Key,
            [.. entry.Value.Ops],
            JsonNamingPolicy.CamelCase.ConvertName(entry.Value.Kind.ToString()),
            CleanupConditionFields.History.Contains(entry.Key),
            CleanupConditionFields.Version.Contains(entry.Key),
            [.. entry.Value.TopLevelOnly ?? new HashSet<string>()],
            entry.Value.Scopes,
            entry.Value.Facet))],
        [.. CleanupConditionOps.WatchedByValues],
        [.. CleanupConditionOps.Resolutions],
        new CleanupTreeLimits(MaxDepth, MaxNodes, MaxListValues, MaxStringLength, MaxNumber));

    private static HashSet<string> Set(params string[] values) => new(values, StringComparer.Ordinal);

    /// <summary>Liest den gespeicherten Baum. <c>{}</c> oder leer = leere Gruppe.</summary>
    public static CleanupConditionNode Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Empty;
        var node = JsonSerializer.Deserialize<CleanupConditionNode>(json, Json);
        return node is null || (node.Group is null && node.Field is null) ? Empty : node;
    }

    public static string Write(CleanupConditionNode node) => JsonSerializer.Serialize(node, Json);

    public static CleanupConditionNode Empty { get; } = new(CleanupConditionOps.And, []);

    /// <summary>Alle Felder des Baums (für den Historien-Check D19 und den Auslöser <c>diskFreePercent</c>).</summary>
    public static IEnumerable<string> Fields(CleanupConditionNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Field is { } field)
            yield return field;
        foreach (var child in node.Children ?? [])
        {
            foreach (var nested in Fields(child))
                yield return nested;
        }
    }

    /// <summary>
    /// Kommt <paramref name="field"/> irgendwo im Baum vor? Für Prüfungen über Aktion und Bedingungen hinweg (Review N-2:
    /// <c>MoveToTrash</c> mit <c>diskFreePercent</c>, Historien-Felder D19), eine Stelle für Regel-Dienst und Aktionen.
    /// </summary>
    public static bool UsesField(CleanupConditionNode node, string field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return Fields(node).Contains(field, StringComparer.Ordinal);
    }

    /// <summary>Prüft Aufbau, Felder, Operatoren und Werte. <c>null</c> = gültig.</summary>
    public static CleanupConditionError? Validate(CleanupConditionNode? node)
    {
        if (node is null)
            return new CleanupConditionError("", "The condition tree is missing.", ProblemText.Of("problems.cleanup.rule.condition_invalid.missing"));
        var count = 0;
        return Check(node, "", 1, ref count);
    }

    private static CleanupConditionError? Check(CleanupConditionNode node, string path, int depth, ref int count)
    {
        if (++count > MaxNodes)
            return new CleanupConditionError(path, $"At most {MaxNodes} nodes.", ProblemText.Of("problems.cleanup.rule.condition_invalid.too_many_nodes", ("max", MaxNodes)));
        if (depth > MaxDepth)
            return new CleanupConditionError(path, $"At most {MaxDepth} levels.", ProblemText.Of("problems.cleanup.rule.condition_invalid.too_deep", ("max", MaxDepth)));
        if (node.Group is { } group)
        {
            if (node.Field is not null || node.Op is not null || node.Value is not null)
                return new CleanupConditionError(path, "A group has no field, operator or value.", ProblemText.Of("problems.cleanup.rule.condition_invalid.group_with_condition"));
            if (group is not (CleanupConditionOps.And or CleanupConditionOps.Or))
                return new CleanupConditionError(Join(path, "group"), "Use 'and' or 'or'.", ProblemText.Of("problems.cleanup.rule.condition_invalid.group_operator"));
            var children = node.Children ?? [];
            for (var i = 0; i < children.Count; i++)
            {
                if (Check(children[i], Join(path, $"children[{i}]"), depth + 1, ref count) is { } error)
                    return error;
            }
            return null;
        }
        if (node.Children is not null)
            return new CleanupConditionError(path, "A condition has no children.", ProblemText.Of("problems.cleanup.rule.condition_invalid.condition_with_children"));
        if (node.Field is null || !Specs.TryGetValue(node.Field, out var spec))
            return new CleanupConditionError(Join(path, "field"), "Unknown field.", ProblemText.Of("problems.cleanup.rule.condition_invalid.unknown_field"));
        if (node.Op is null || !spec.Ops.Contains(node.Op))
        {
            return new CleanupConditionError(Join(path, "op"), $"Operators for {node.Field}: {string.Join(", ", spec.Ops)}.",
                ProblemText.Of("problems.cleanup.rule.condition_invalid.operator", ("field", node.Field), ("operators", string.Join(", ", spec.Ops))));
        }
        var kind = node.Op == CleanupConditionOps.Never ? ValueKind.None : spec.Kind;
        return CheckValue(node.Value, kind) ? null : new CleanupConditionError(Join(path, "value"), "Invalid value for this field.", ValueText(kind, node.Field));
    }

    private static bool CheckValue(JsonElement? value, ValueKind kind)
    {
        if (kind == ValueKind.None)
            return value is null || value.Value.ValueKind == JsonValueKind.Null;
        if (value is not { } v)
            return false;
        return kind switch
        {
            ValueKind.Number => v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && d >= 0 && d <= MaxNumber,
            ValueKind.Bool => v.ValueKind is JsonValueKind.True or JsonValueKind.False,
            ValueKind.WatchedBy => v.ValueKind == JsonValueKind.String && CleanupConditionOps.WatchedByValues.Contains(v.GetString()!),
            ValueKind.Resolution => v.ValueKind == JsonValueKind.String && CleanupConditionOps.Resolutions.Contains(v.GetString()!),
            ValueKind.StringList => v.ValueKind == JsonValueKind.Array && v.GetArrayLength() is > 0 and <= MaxListValues
                && v.EnumerateArray().All(e => e.ValueKind == JsonValueKind.String && e.GetString() is { Length: > 0 and <= MaxStringLength }),
            _ => false,
        };
    }

    private static ProblemText ValueText(ValueKind kind, string field) => kind switch
    {
        ValueKind.Number => ProblemText.Of("problems.cleanup.rule.condition_invalid.value_number", ("field", field), ("max", MaxNumber)),
        ValueKind.Bool => ProblemText.Of("problems.cleanup.rule.condition_invalid.value_bool", ("field", field)),
        ValueKind.WatchedBy => ProblemText.Of("problems.cleanup.rule.condition_invalid.value_choice", ("field", field),
            ("choices", string.Join(", ", CleanupConditionOps.WatchedByValues))),
        ValueKind.Resolution => ProblemText.Of("problems.cleanup.rule.condition_invalid.value_choice", ("field", field),
            ("choices", string.Join(", ", CleanupConditionOps.Resolutions))),
        ValueKind.StringList => ProblemText.Of("problems.cleanup.rule.condition_invalid.value_list", ("field", field), ("maxValues", MaxListValues),
            ("maxLength", MaxStringLength)),
        _ => ProblemText.Of("problems.cleanup.rule.condition_invalid.value_none", ("field", field)),
    };

    private static string Join(string path, string segment) => path.Length == 0 ? segment : $"{path}.{segment}";
}
