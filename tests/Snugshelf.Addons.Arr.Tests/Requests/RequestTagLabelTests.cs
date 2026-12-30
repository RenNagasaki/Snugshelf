using System.Text.RegularExpressions;

namespace Snugshelf.Addons.Arr.Tests;

public sealed partial class RequestTagLabelTests
{
    private static readonly Guid Id = Guid.Parse("0193a1b2-0000-7000-8000-00000000abcd");

    [GeneratedRegex("^[a-z0-9-]+$")]
    private static partial Regex ArrTag();

    [Theory]
    [InlineData("anna", "snugshelf-anna-0000abcd")]
    [InlineData("Jean-Luc Picard", "snugshelf-jean-luc-picard-0000abcd")]
    [InlineData("Zo\u00EB_Salda\u00F1a!!", "snugshelf-zoe-saldana-0000abcd")]
    [InlineData("Stra\u00DFe 42", "snugshelf-strasse-42-0000abcd")]
    [InlineData("--x--", "snugshelf-x-0000abcd")]
    [InlineData("J\u00FCrgen M\u00FCller", "snugshelf-jurgen-muller-0000abcd")]
    [InlineData("\u00C6\u0153 \u00D8\u0111\u0141 \u1E9E", "snugshelf-aeoe-odl-ss-0000abcd")]
    [InlineData("a_b.c", "snugshelf-a-b-c-0000abcd")]
    [InlineData("\U0001F3AC\U0001F37F", "snugshelf-user-0000abcd")]
    [InlineData("\u6771\u4EAC", "snugshelf-user-0000abcd")]
    [InlineData("", "snugshelf-user-0000abcd")]
    public void Label_is_a_slug_with_the_id_tail(string name, string expected)
    {
        var label = RequestTagLabel.For(Id, name);

        Assert.Equal(expected, label);
        Assert.Matches(ArrTag(), label);
    }

    [Fact]
    public void Long_names_are_cut_without_a_trailing_dash()
    {
        var label = RequestTagLabel.For(Id, new string('a', 39) + " bbbb");

        Assert.Equal("snugshelf-" + new string('a', 39) + "-0000abcd", label);
        Assert.Matches(ArrTag(), label);
    }

    [Fact]
    public void Users_with_the_same_name_get_different_labels()
    {
        Assert.NotEqual(RequestTagLabel.For(Guid.CreateVersion7(), "anna"), RequestTagLabel.For(Guid.CreateVersion7(), "anna"));
    }
}
