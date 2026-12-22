using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>
/// The fixed catalogue of the import source <c>fullimport</c>: a posix server <see cref="InstanceKey"/> with library
/// <c>1</c> (movies) and <c>2</c> (shows, episodes only, <c>Numbering = file</c>), all paths below <see cref="Root"/>; the
/// accounts <c>owner</c> and <c>guest</c>; external ids are keys of the <c>bookdb</c> catalogue of <c>Fixtures.Library</c>.
/// The movie <see cref="LostReel"/> is meant to have no local counterpart.
/// </summary>
public static class FullImportCatalogue
{
    public const string Root = "/fullimport";
    public const string InstanceKey = "fullimport-server";
    public const string ServerName = "Full server";
    public const string Version = "1.0";
    public const string Provider = "bookdb";
    public const string MoviesLibrary = "1";
    public const string ShowsLibrary = "2";
    public const string Owner = "owner";
    public const string Guest = "guest";
    public const string ShowTitle = "The Long Road";
    public const string ShowKey = "long-road";
    public const string LostReel = "1:lost-reel";
    public const string PlaylistKey = "pl-1";

    public static readonly DateTimeOffset Created = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static IReadOnlyList<ImportLibrary> Libraries { get; } =
    [
        new(MoviesLibrary, "Full movies", ImportItemKinds.Movie, Created),
        new(ShowsLibrary, "Full shows", ImportItemKinds.Show, Created),
    ];

    public static IReadOnlyList<ImportAccount> Accounts { get; } =
    [
        new(Owner, "Owner", "owner@example.org", ImportAccountAccess.Full),
        new(Guest, "Guest", "guest@example.org", ImportAccountAccess.Full),
    ];

    public static IReadOnlyList<ImportItem> Items { get; } =
    [
        Movie("pocket-guide", "Pocket Guide", 2010, 1),
        Movie("quiet-harbour", "Quiet Harbour", 2004, 2),
        Movie("lost-reel", "Lost Reel", 1987, 3),
        Episode(1),
        Episode(2),
        Episode(3),
    ];

    /// <summary>The owner's watchlist: <c>bookdb</c> <c>harbour</c>, a title the import catalogue does not hold; the guest's is private.</summary>
    public static ImportWatchlistRead WatchlistOf(string accountKey) => accountKey == Owner
        ? new ImportWatchlistRead([new ImportWatchlistEntry(ImportWatchlistKinds.Series, "Harbour Tales", 1999, [new ImportExternalId(Provider, "harbour")], Created)], false)
        : ImportWatchlistRead.Hidden;

    public static ImportPlaylist Playlist { get; } = new(PlaylistKey, "Full favourites", ["1:pocket-guide", "2:long-road:s01e01"]);

    public static bool IsAccount(string? key) => key is Owner or Guest;

    public static string? LibraryOf(string itemKey) => Items.FirstOrDefault(i => i.Key == itemKey)?.LibraryKey;

    private static ImportItem Movie(string key, string title, int year, int day) =>
        new($"{MoviesLibrary}:{key}", MoviesLibrary, ImportItemKinds.Movie, new Dictionary<string, string> { [Provider] = key }, null,
            $"{Root}/movies/{title} ({year})/{title} ({year}).mkv", title, year, Created.AddDays(day), true);

    private static ImportItem Episode(int number) =>
        new($"{ShowsLibrary}:{ShowKey}:s01e0{number}", ShowsLibrary, ImportItemKinds.Episode, new Dictionary<string, string>(),
            new ImportEpisode(new Dictionary<string, string> { [Provider] = ShowKey }, 1, number, "file", null),
            $"{Root}/shows/{ShowTitle}/Season 01/{ShowTitle} - S01E0{number}.mkv", $"Episode {number}", 2001, Created.AddDays(10 + number), true);
}
