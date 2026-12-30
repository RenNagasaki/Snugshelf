using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.Server.Tests.Addons;

/// <summary>The value check of an addon's refusal: the field and the text variant of contract 1.10.0.</summary>
public sealed class RefusalValueCheckTests
{
    private static string? Check(string? field, string? variant) =>
        ServiceValueChecks.Validation(RequestValidation.Invalid("overrides_invalid", "Refused.", field, variant, null), 100);

    [Fact]
    public void A_field_and_a_variant_up_to_their_length_are_accepted()
    {
        Assert.Null(Check(null, null));
        Assert.Null(Check(new string('f', 200), new string('v', 64)));
    }

    [Theory]
    [InlineData(201, "f")]
    [InlineData(1, "field\n")]
    public void A_long_field_or_one_with_control_characters_is_refused(int times, string part) =>
        Assert.Equal("the field of the refusal is longer than 200 characters or has control characters.",
            Check(string.Concat(Enumerable.Repeat(part, times)), null));

    [Fact]
    public void A_long_variant_is_refused() =>
        Assert.Equal("the text variant is longer than 64 characters.", Check("tags", new string('v', 65)));
}
