using Snugshelf.Addons.Abstractions.LibraryTypes;

namespace Snugshelf.Addons.Abstractions.Tests.LibraryTypes;

/// <summary>The name, role and engine rules of item kinds and library types (contract 1.3.0, ADDONS.md 2.2, 5.3).</summary>
public sealed class KindDescriptorTests
{
    private static readonly string Longest = "a" + new string('b', 31);

    [Fact]
    public void A_32_character_name_is_accepted_for_a_kind_and_a_library_type()
    {
        var kind = new KindDescriptor(Longest, KindRole.Series, KindFlags.Listed);

        Assert.Equal((32, Longest, true), (Longest.Length, kind.Name, LibraryTypeRules.IsValidName(Longest)));
    }

    [Theory]
    [InlineData("abbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb")]
    [InlineData("Book")]
    [InlineData("-book")]
    [InlineData("book series")]
    [InlineData("book:series")]
    [InlineData("")]
    public void Any_other_name_is_refused(string name)
    {
        Assert.False(LibraryTypeRules.IsValidName(name));
        Assert.Throws<ArgumentException>(() => new KindDescriptor(name, KindRole.Series, KindFlags.Listed));
    }

    [Theory]
    [InlineData(KindRole.Standalone)]
    [InlineData(KindRole.SeriesEntry)]
    public void A_playable_kind_without_an_engine_is_refused(KindRole role)
    {
        var error = Assert.Throws<ArgumentException>(() => new KindDescriptor("book", role, KindFlags.Progress));

        Assert.Equal(("engine", $"Kind 'book' has the playable role {role} and needs an engine. (Parameter 'engine')"), (error.ParamName, error.Message));
    }

    [Theory]
    [InlineData(KindRole.Series)]
    [InlineData(KindRole.SeriesGroup)]
    public void A_container_kind_with_an_engine_is_refused(KindRole role)
    {
        var error = Assert.Throws<ArgumentException>(() => new KindDescriptor("shelf", role, KindFlags.Listed, engine: Engines.PageReader));

        Assert.Equal(("engine", $"Kind 'shelf' has the container role {role} and takes no engine. (Parameter 'engine')"), (error.ParamName, error.Message));
    }

    [Fact]
    public void An_engine_outside_the_native_list_is_refused()
    {
        var error = Assert.Throws<ArgumentException>(() => new KindDescriptor("book", KindRole.SeriesEntry, KindFlags.Progress, engine: "pdf-viewer"));

        Assert.Contains("engine 'pdf-viewer' is not one of video-player, audio-player, page-reader, epub-reader, youtube-embed", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_flags_role_or_content_kind_are_refused()
    {
        Assert.Throws<ArgumentException>(() => new KindDescriptor("book", KindRole.Series, (KindFlags)8));
        Assert.Throws<ArgumentException>(() => new KindDescriptor("book", (KindRole)9, KindFlags.None));
        Assert.Throws<ArgumentException>(() => new KindDescriptor("book", KindRole.Series, KindFlags.None, (KindContent)5));
    }

    [Fact]
    public void Two_descriptors_are_equal_only_with_every_value_equal()
    {
        var book = new KindDescriptor("book", KindRole.SeriesEntry, KindFlags.Progress | KindFlags.Listed, engine: Engines.PageReader);

        Assert.Equal(book, new KindDescriptor("book", KindRole.SeriesEntry, KindFlags.Progress | KindFlags.Listed, engine: Engines.PageReader));
        Assert.NotEqual(book, new KindDescriptor("book", KindRole.SeriesEntry, KindFlags.Progress | KindFlags.Listed, engine: Engines.EpubReader));
        Assert.NotEqual(book, new KindDescriptor("book", KindRole.SeriesEntry, KindFlags.Progress, engine: Engines.PageReader));
        Assert.NotEqual(book, new KindDescriptor("book", KindRole.Standalone, KindFlags.Progress | KindFlags.Listed, engine: Engines.PageReader));
    }

    [Theory]
    [InlineData(new[] { KindRole.Standalone }, true)]
    [InlineData(new[] { KindRole.Series, KindRole.SeriesGroup, KindRole.SeriesEntry }, true)]
    [InlineData(new[] { KindRole.SeriesEntry, KindRole.Series, KindRole.Standalone }, true)]
    [InlineData(new[] { KindRole.Series, KindRole.SeriesEntry }, false)]
    [InlineData(new[] { KindRole.SeriesGroup, KindRole.SeriesEntry }, false)]
    [InlineData(new KindRole[0], false)]
    public void Kinds_form_a_chain_with_a_standalone_or_the_three_series_roles(KindRole[] roles, bool expected) =>
        Assert.Equal(expected, KindRoles.FormChain(roles));

    [Fact]
    public void A_settings_problem_code_has_no_whitespace() =>
        Assert.Throws<ArgumentException>(() => new SettingsProblem("shelf color"));
}
