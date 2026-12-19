using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.Metadata.Themes;

namespace Snugshelf.Metadata.Tests;

/// <summary>Which theme variant a user hears (D162) and the built-in tvthemes source.</summary>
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
    public async Task Tvthemes_offers_one_mp3_without_language_only_for_shows_with_a_tvdb_id()
    {
        IReadOnlyDictionary<string, string> ids = new Dictionary<string, string> { ["tvdb"] = "121361" };
        var show = await TvThemesSource.Entry.FindAsync(new ThemeSourceQuery(ThemeContentKinds.Series, "Game of Thrones", 2011, ids, "en"), TestContext.Current.CancellationToken);
        var movie = await TvThemesSource.Entry.FindAsync(new ThemeSourceQuery(ThemeContentKinds.Movie, "Heat", 1995, ids, "en"), TestContext.Current.CancellationToken);
        var noId = await TvThemesSource.Entry.FindAsync(
            new ThemeSourceQuery(ThemeContentKinds.Series, "X", null, new Dictionary<string, string> { ["tvdb"] = "abc" }, null), TestContext.Current.CancellationToken);

        Assert.Equal(ItemTheme.TvThemesSourceName, TvThemesSource.Entry.Name);
        Assert.Equal([new ThemeSourceCandidate(new Uri("https://tvthemes.plexapp.com/121361.mp3"), null, "audio/mpeg")], show);
        Assert.Empty(movie);
        Assert.Empty(noId);
    }
}
