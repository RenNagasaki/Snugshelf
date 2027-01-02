using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Addons.Plex.Tests;

public sealed class PlexValuesTests
{
    [Theory]
    [InlineData("Moor", "Moor")]
    [InlineData("Mo\u0000or\n\u0085", "Moor")]
    [InlineData("", "")]
    [InlineData(null, null)]
    public void Control_characters_are_removed_from_a_title(string? title, string? expected) => Assert.Equal(expected, PlexValues.Title(title));

    [Fact]
    public void A_title_is_cut_at_500_characters_and_never_through_an_emoji()
    {
        var full = new string('a', 500);

        Assert.Equal(full, PlexValues.Title(full));
        Assert.Equal(full, PlexValues.Title(full + "b"));
        Assert.Equal(new string('a', 499), PlexValues.Title(new string('a', 499) + "\U0001F3AC" + "b"));
        Assert.Equal(new string('a', 498) + "\U0001F3AC", PlexValues.Title(new string('a', 498) + "\U0001F3AC" + "b"));
        Assert.Equal(full, PlexValues.Title("\t" + full));
    }

    [Fact]
    public void A_path_stays_as_it_is_or_is_none()
    {
        var longest = "/" + new string('p', ImportRules.MaxPathLength - 1);

        Assert.Equal("/data/a\nb.mkv", PlexValues.Path("/data/a\nb.mkv"));
        Assert.Equal(longest, PlexValues.Path(longest));
        Assert.Null(PlexValues.Path(longest + "p"));
        Assert.Null(PlexValues.Path("/data/a\0.mkv"));
        Assert.Null(PlexValues.Path(""));
        Assert.Null(PlexValues.Path(null));
    }

    [Theory]
    [InlineData(nameof(PlexValues.LibraryKey), 256)]
    [InlineData(nameof(PlexValues.ItemKey), 512)]
    [InlineData(nameof(PlexValues.PlayKey), 512)]
    [InlineData(nameof(PlexValues.AccountKey), 200)]
    [InlineData(nameof(PlexValues.InstanceKey), 256)]
    [InlineData(nameof(PlexValues.Opaque), 4096)]
    public void A_key_is_kept_or_refused_but_never_changed(string rule, int width)
    {
        Func<string?, string?> check = rule switch
        {
            nameof(PlexValues.LibraryKey) => PlexValues.LibraryKey,
            nameof(PlexValues.ItemKey) => PlexValues.ItemKey,
            nameof(PlexValues.PlayKey) => PlexValues.PlayKey,
            nameof(PlexValues.AccountKey) => PlexValues.AccountKey,
            nameof(PlexValues.InstanceKey) => PlexValues.InstanceKey,
            _ => PlexValues.Opaque,
        };
        var longest = new string('k', width);

        Assert.Equal([longest, null, null, null, null], new[] { longest, longest + "k", "k\u0001", "", null }.Select(check));
    }

    [Theory]
    [InlineData("tmdb", "603", true)]
    [InlineData("tmdb", "", false)]
    [InlineData("tmdb", "6\u00003", false)]
    [InlineData("TMDB", "603", false)]
    public void An_external_id_needs_a_valid_provider_and_value(string provider, string value, bool expected) =>
        Assert.Equal(expected, PlexValues.IsExternalId(provider, value));

    [Fact]
    public void Of_two_libraries_with_one_key_the_first_counts_and_one_with_an_invalid_key_is_left_out()
    {
        var movies = new ImportLibrary("1", "Mo\u0000vies", ImportItemKinds.Movie, null);

        var libraries = PlexValues.Libraries([movies, movies with { Name = "Again" }, new("2\u0001", "Bad", ImportItemKinds.Show, null), new("3", "Shows", ImportItemKinds.Show, null)]);

        Assert.Equal([movies with { Name = "Movies" }, new("3", "Shows", ImportItemKinds.Show, null)], libraries);
    }

    [Fact]
    public void Entries_left_out_are_one_warning_with_nothing_but_their_number()
    {
        var log = new RecordingLogger();

        PlexValues.LogLeftOut(log, 3);

        var (level, values) = Assert.Single(log.Entries);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Equal(3, Assert.Single(values, v => v.Name != "{OriginalFormat}").Value);
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, List<(string Name, object? Value)> Values)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = Assert.IsAssignableFrom<IReadOnlyList<KeyValuePair<string, object?>>>(state);
            var pairs = new List<(string, object?)>();
            foreach (var (name, value) in values)
                pairs.Add((name, value));
            Entries.Add((logLevel, pairs));
        }
    }
}
