using System.Reflection;
using System.Text.Json;
using Snugshelf.Core.Cleanup;

namespace Snugshelf.Core.Tests;

/// <summary>
/// <c>GET /cleanup/rules/vocabulary</c> sagt dasselbe wie <see cref="CleanupConditions.Validate"/>: jedes Feld mit jedem
/// genannten Operator und einem Wert seiner Art ist gültig, ein nicht genannter Operator nicht, die Grenzen stimmen.
/// </summary>
public sealed class CleanupVocabularyTests
{
    private static readonly CleanupVocabulary Vocabulary = CleanupConditions.Vocabulary;

    private static JsonElement? Sample(CleanupFieldVocabulary field, string op) => op == CleanupConditionOps.Never ? null : field.ValueKind switch
    {
        "number" => JsonSerializer.SerializeToElement(Vocabulary.Limits.MaxNumber),
        "bool" => JsonSerializer.SerializeToElement(true),
        "watchedBy" => JsonSerializer.SerializeToElement(Vocabulary.WatchedByValues[^1]),
        "resolution" => JsonSerializer.SerializeToElement(Vocabulary.Resolutions[^1]),
        "stringList" => JsonSerializer.SerializeToElement(Enumerable.Repeat(new string('x', Vocabulary.Limits.MaxStringLength), Vocabulary.Limits.MaxListValues)),
        _ => throw new InvalidOperationException($"Unknown value kind {field.ValueKind}"),
    };

    private static CleanupConditionError? Check(string field, string op, JsonElement? value) =>
        CleanupConditions.Validate(new CleanupConditionNode(CleanupConditionOps.And, [new CleanupConditionNode(Field: field, Op: op, Value: value)]));

    [Fact]
    public void Every_field_constant_is_in_the_vocabulary_once()
    {
        var constants = typeof(CleanupConditionFields).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).Order(StringComparer.Ordinal);
        Assert.Equal(constants, Vocabulary.Fields.Select(f => f.Field).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_listed_operator_accepts_a_value_of_its_kind_at_the_limits()
    {
        Assert.All(Vocabulary.Fields, field => Assert.All(field.Ops, op => Assert.Null(Check(field.Field, op, Sample(field, op)))));
    }

    [Fact]
    public void Values_past_the_limits_are_refused()
    {
        var number = Vocabulary.Fields.First(f => f.ValueKind == "number");
        var list = Vocabulary.Fields.First(f => f.ValueKind == "stringList");
        Assert.NotNull(Check(number.Field, number.Ops[0], JsonSerializer.SerializeToElement(Vocabulary.Limits.MaxNumber + 1)));
        Assert.NotNull(Check(list.Field, list.Ops[0], JsonSerializer.SerializeToElement(Enumerable.Repeat("x", Vocabulary.Limits.MaxListValues + 1))));
        Assert.NotNull(Check(list.Field, list.Ops[0], JsonSerializer.SerializeToElement(new[] { new string('x', Vocabulary.Limits.MaxStringLength + 1) })));
    }

    [Fact]
    public void Operators_not_listed_are_refused()
    {
        string[] all = [CleanupConditionOps.Greater, CleanupConditionOps.Less, CleanupConditionOps.Equal, CleanupConditionOps.Never, CleanupConditionOps.In, CleanupConditionOps.NotIn];
        Assert.All(Vocabulary.Fields, field => Assert.All(all.Except(field.Ops),
            op => Assert.Equal("children[0].op", Check(field.Field, op, Sample(field, field.Ops[0]))?.Path)));
    }

    [Fact]
    public void Flags_match_the_rule_tables()
    {
        Assert.Equal(CleanupConditionFields.History.Order(StringComparer.Ordinal), Vocabulary.Fields.Where(f => f.History).Select(f => f.Field).Order(StringComparer.Ordinal));
        Assert.Equal(CleanupConditionFields.Version.Order(StringComparer.Ordinal), Vocabulary.Fields.Where(f => f.VersionOnly).Select(f => f.Field).Order(StringComparer.Ordinal));
        Assert.Equal(["collection:notIn", "diskFreePercent:<", "tag:notIn"],
            Vocabulary.Fields.SelectMany(f => f.TopLevelOnly.Select(op => $"{f.Field}:{op}")).Order(StringComparer.Ordinal));
        Assert.All(Vocabulary.Fields, f => Assert.All(f.Ops, op => Assert.Equal(f.TopLevelOnly.Contains(op), CleanupConditions.IsTopLevelOnly(f.Field, op))));
        var scoped = Assert.Single(Vocabulary.Fields, f => f.Scopes is not null);
        Assert.Equal(CleanupConditionFields.HasNewerVersion, scoped.Field);
        Assert.Equal([Entities.CleanupScope.MediaVersion], scoped.Scopes!);
        Assert.False(CleanupConditions.AllowedIn(CleanupConditionFields.HasNewerVersion, Entities.CleanupScope.Episode));
        Assert.True(CleanupConditions.AllowedIn(CleanupConditionFields.SizeGb, Entities.CleanupScope.Show));
    }

    [Fact]
    public void Limits_are_the_ones_validate_enforces()
    {
        Assert.Equal(new CleanupTreeLimits(CleanupConditions.MaxDepth, CleanupConditions.MaxNodes, CleanupConditions.MaxListValues,
            CleanupConditions.MaxStringLength, CleanupConditions.MaxNumber), Vocabulary.Limits);
        var deep = new CleanupConditionNode(Field: CleanupConditionFields.SizeGb, Op: CleanupConditionOps.Less, Value: JsonSerializer.SerializeToElement(1));
        for (var i = 1; i < Vocabulary.Limits.MaxDepth; i++)
            deep = new CleanupConditionNode(CleanupConditionOps.And, [deep]);
        Assert.Null(CleanupConditions.Validate(deep));
        Assert.NotNull(CleanupConditions.Validate(new CleanupConditionNode(CleanupConditionOps.And, [deep])));
    }
}
