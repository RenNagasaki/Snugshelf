using Snugshelf.Addons.Abstractions.Requests;

namespace Snugshelf.IntegrationTests.Addons.HostServices;

/// <summary>The refusal with field, text variant and arguments of <see cref="RequestValidation"/> (contract 1.10.0).</summary>
public sealed class RequestRefusalTests
{
    [Fact]
    public void A_refusal_keeps_field_variant_and_a_copy_of_the_arguments()
    {
        var arguments = new Dictionary<string, object?> { ["max"] = 20 };

        var refusal = RequestValidation.Invalid("overrides_invalid", "At most 20 tags.", "tags", "tags", arguments);
        arguments["max"] = 1;

        Assert.Equal((false, null, "overrides_invalid", "At most 20 tags.", "tags", "tags"),
            (refusal.IsValid, refusal.NormalizedJson, refusal.Code, refusal.Message, refusal.Field, refusal.Variant));
        Assert.Equal([KeyValuePair.Create("max", (object?)20)], refusal.Arguments!);
    }

    [Fact]
    public void A_refusal_of_contract_1_5_names_no_field_and_no_text()
    {
        var refusal = RequestValidation.Invalid("overrides_invalid", "No overrides.");

        Assert.Equal(("overrides_invalid", "No overrides.", null, null, null),
            (refusal.Code, refusal.Message, refusal.Field, refusal.Variant, refusal.Arguments));
    }

    [Theory]
    [InlineData(" ", "tags", "tags", "code")]
    [InlineData("overrides_invalid", "", "tags", "field")]
    [InlineData("overrides_invalid", " ", "tags", "field")]
    [InlineData("overrides_invalid", "tags", "", "variant")]
    [InlineData("overrides_invalid", "tags", "two words", "variant")]
    public void A_refusal_refuses_a_blank_code_or_field_and_a_spaced_variant(string code, string field, string variant, string parameter) =>
        Assert.Equal(parameter, Assert.Throws<ArgumentException>(() => RequestValidation.Invalid(code, null, field, variant, null)).ParamName);
}
