using Snugshelf.Server.Auth;

namespace Snugshelf.Server.Tests;

/// <summary>Einladungs- und Reset-Codes (D42): 26 Zeichen Crockford-Base32 in 7 Gruppen, nachsichtig beim Einlösen.</summary>
public sealed class AccessCodeTests
{
    [Fact]
    public void Generated_codes_have_26_symbols_in_seven_groups_and_differ()
    {
        var codes = Enumerable.Range(0, 200).Select(_ => AccessCodes.Generate()).ToList();

        Assert.All(codes, c => Assert.Matches("^([0-9A-HJKMNP-TV-Z]{4}-){6}[0-9A-HJKMNP-TV-Z]{2}$", c));
        Assert.Equal(codes.Count, codes.Distinct(StringComparer.Ordinal).Count());
        // 26 Zeichen zu je 5 Bit: mindestens 128 Bit Zufall.
        Assert.True(AccessCodes.Length * 5 >= 128);
    }

    [Theory]
    [InlineData("abcd-efgh-jkmn-pqrs-tvwx-yz01-23", "ABCDEFGHJKMNPQRSTVWXYZ0123")]
    [InlineData(" OOOO IIII LLLL-0000-1111-2222-33 ", "00001111111100001111222233")]
    public void Normalize_ignores_case_spaces_and_dashes_and_maps_lookalikes(string input, string expected) =>
        Assert.Equal(expected, AccessCodes.Normalize(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("UUUU-0000-0000-0000-0000-0000-00")]
    [InlineData("0000-0000-0000-0000-0000-0000-0")]
    [InlineData("0000-0000-0000-0000-0000-0000-000")]
    public void Normalize_rejects_what_cannot_be_a_code(string? input) =>
        Assert.Null(AccessCodes.Normalize(input));

    [Fact]
    public void Hash_is_the_same_for_every_spelling()
    {
        var code = AccessCodes.Generate();

        Assert.Equal(AccessCodes.HashInput(code), AccessCodes.HashInput(code.ToLowerInvariant().Replace('-', ' ')));
        Assert.Equal(64, AccessCodes.HashInput(code)!.Length);
    }

    [Fact]
    public void User_codes_have_8_symbols_in_two_groups_and_differ()
    {
        var codes = Enumerable.Range(0, 200).Select(_ => AccessCodes.Generate(8)).ToList();

        Assert.All(codes, c => Assert.Matches("^[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}$", c));
        Assert.True(codes.Distinct(StringComparer.Ordinal).Count() > 190);
    }

    [Theory]
    [InlineData("abcd-efgh", "ABCDEFGH")]
    [InlineData(" oil0 - 1lio ", "01101110")]
    [InlineData("ABCDEFGH", "ABCDEFGH")]
    public void Normalize_with_length_8_ignores_case_spaces_and_dashes_and_maps_lookalikes(string input, string expected) =>
        Assert.Equal(expected, AccessCodes.Normalize(input, 8));

    [Theory]
    [InlineData("ABCD-EFG")]
    [InlineData("ABCD-EFGHJ")]
    [InlineData("ABCD-EFGU")]
    public void Normalize_with_length_8_rejects_other_lengths_and_symbols(string input) =>
        Assert.Null(AccessCodes.Normalize(input, 8));

    [Fact]
    public void The_26_symbol_methods_keep_their_behavior()
    {
        var code = AccessCodes.Generate();

        Assert.Equal(AccessCodes.Normalize(code), AccessCodes.Normalize(code, AccessCodes.Length));
        Assert.Equal(AccessCodes.HashInput(code), AccessCodes.HashInput(code, AccessCodes.Length));
        Assert.Null(AccessCodes.Normalize("ABCD-EFGH"));
        Assert.Equal(AccessCodes.Hash("ABCDEFGH"), AccessCodes.HashInput("abcd efgh", 8));
    }
}
