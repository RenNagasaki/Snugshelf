using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Themes;

namespace Snugshelf.Metadata.Tests;

/// <summary>Which theme variant a user hears (D162).</summary>
public sealed class ThemeSelectionTests
{
    private const string Addon = "org.example.full:themes";

    private static readonly IReadOnlyList<string> Order = [ItemTheme.TvThemesSourceName, Addon];

    private static ItemTheme Row(string? language, ThemeState state = ThemeState.Downloaded, string source = Addon) => new()
    {
        Id = Guid.CreateVersion7(), ItemId = Guid.Empty, Language = language, State = state, SourceName = source,
        Path = (language ?? "none") + "-" + source, UpdatedAt = DateTimeOffset.UnixEpoch,
    };

    private static string? Pick(string? original, bool ownLanguage, params ItemTheme[] rows) =>
        ThemeSelection.Select(rows, original, "de", ownLanguage, Order) is { } row ? row.Language ?? "null" : null;

    public static TheoryData<string?, bool, string?[], string?> Table() => new()
    {
        // Japanese original, German user: the original with the option off, the user language with it on.
        { "ja", false, ["ja", null, "de"], "ja" },
        { "ja", true, ["ja", null, "de"], "de" },
        { "ja", false, [null, "de"], "null" },
        { "ja", true, ["ja"], "ja" },
        { null, false, [null, "de"], "null" },
        { null, false, ["fr", "de"], "de" },
        { "ja", false, ["fr"], "fr" },
        { "en", true, [null, "en"], "en" },
        { "ja", false, [], null },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void Selection_table(string? original, bool ownLanguage, string?[] languages, string? expected) =>
        Assert.Equal(expected, Pick(original, ownLanguage, [.. languages.Select(l => Row(l))]));

    [Fact]
    public void Missing_rows_are_never_selected()
    {
        Assert.Null(Pick("ja", false, Row("ja", ThemeState.Missing), Row(null, ThemeState.Missing)));
        Assert.Equal("de", Pick("ja", false, Row("ja", ThemeState.Missing), Row("de")));
    }

    [Fact]
    public void Within_a_language_local_wins_then_the_source_order()
    {
        var addon = Row("ja", ThemeState.Downloaded, Addon);
        var tvthemes = Row("ja", ThemeState.Downloaded, ItemTheme.TvThemesSourceName);
        var local = Row("ja", ThemeState.Local, ItemTheme.LocalSourceName);
        var unknown = Row("ja", ThemeState.Downloaded, "org.example.gone:themes");

        Assert.Same(tvthemes, ThemeSelection.Select([unknown, addon, tvthemes], "ja", "de", false, Order));
        Assert.Same(local, ThemeSelection.Select([unknown, addon, tvthemes, local], "ja", "de", false, Order));
        Assert.Same(unknown, ThemeSelection.Select([unknown], "ja", "de", false, Order));
    }

    [Fact]
    public void A_row_stored_under_the_earlier_tvthemes_name_keeps_the_rank_of_tvthemes()
    {
        var addon = Row("ja", ThemeState.Downloaded, Addon);
        var stored = Row("ja", ThemeState.Downloaded, "snugshelf:tvthemes");

        Assert.Same(stored, ThemeSelection.Select([addon, stored], "ja", "de", false, ["snugshelf.video:tvthemes", Addon]));
    }
}
