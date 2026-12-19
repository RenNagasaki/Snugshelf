using Snugshelf.Core.Security;

namespace Snugshelf.Core.Tests.Addons;

/// <summary>The string-backed audit kind (ADDONS.md 3): core names unchanged, addon kinds <c>&lt;addonId&gt;:&lt;name&gt;</c>.</summary>
public sealed class SecurityAuditKindTests
{
    [Theory]
    [InlineData("Login")]
    [InlineData("LoginFailed")]
    [InlineData("UserDataExported")]
    [InlineData("AddonEnabled")]
    [InlineData("AddonDisabled")]
    [InlineData("ServerRestarted")]
    [InlineData("org.example.full:sync-done")]
    [InlineData("snugshelf.youtube:feed-imported")]
    public void From_and_the_text_round_trip(string text)
    {
        var kind = SecurityAuditKind.From(text);

        Assert.Equal(text, kind.ToString());
        Assert.Equal(text, kind.Value);
        Assert.Equal(kind, SecurityAuditKind.From(kind.ToString()));
    }

    [Fact]
    public void Static_members_carry_their_own_name_and_equal_the_parsed_kind()
    {
        Assert.Equal("LoginFailed", SecurityAuditKind.LoginFailed.ToString());
        Assert.Equal(SecurityAuditKind.LoginFailed, SecurityAuditKind.From("LoginFailed"));
        Assert.True(SecurityAuditKind.From("LoginFailed") == SecurityAuditKind.LoginFailed);
        Assert.NotEqual(SecurityAuditKind.Login, SecurityAuditKind.LoginFailed);
        Assert.Equal("ServerRestarted", SecurityAuditKind.ServerRestarted.Value);
    }

    [Fact]
    public void Every_core_name_is_a_static_member_with_that_name()
    {
        var members = typeof(SecurityAuditKind).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(p => p.PropertyType == typeof(SecurityAuditKind))
            .ToDictionary(p => p.Name, p => ((SecurityAuditKind)p.GetValue(null)!).Value);

        Assert.Equal(members.Keys.Order(StringComparer.Ordinal), SecurityAuditKind.CoreKindNames.Order(StringComparer.Ordinal));
        Assert.All(members, m => Assert.Equal(m.Key, m.Value));
    }

    public static TheoryData<string> Invalid => new()
    {
        "",
        "login",
        "Unknown",
        "LoginFailed ",
        ":sync",
        "org.example.full:",
        "org.example.full:Sync",
        "org.example.full:-sync",
        "orgexample:sync",
        "Org.Example.Full:sync",
        "org.example.full:sync:more",
        "org.example.full:" + new string('a', 65),
        new string('a', 99) + ".b:sync",
        "org." + new string('a', 120) + ":" + new string('b', 64),
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void From_refuses_anything_but_a_core_name_or_an_addon_kind(string text) =>
        Assert.Throws<ArgumentException>(() => SecurityAuditKind.From(text));

    [Fact]
    public void From_refuses_null() =>
        Assert.Throws<ArgumentNullException>(() => SecurityAuditKind.From(null!));

    [Fact]
    public void The_longest_addon_kind_fits_200_characters()
    {
        var id = "org." + new string('a', 96);
        var text = id + ":" + new string('b', 64);

        Assert.Equal((100, 165), (id.Length, SecurityAuditKind.From(text).Value.Length));
        Assert.True(text.Length <= SecurityAuditKind.MaxLength);
    }

    [Fact]
    public void A_default_kind_has_no_usable_value()
    {
        var kind = default(SecurityAuditKind);

        Assert.Throws<InvalidOperationException>(() => kind.Value);
        Assert.Throws<InvalidOperationException>(() => kind.ToString());
    }
}
