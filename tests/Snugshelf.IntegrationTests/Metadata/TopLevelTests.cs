using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>
/// Befund B1-a (m1-bench): Nach dem Vollscan einer großen Bibliothek führt der Scheduler die <c>metadata-refresh</c>-Aufträge
/// zu einem mit allen Item-IDs zusammen. <c>TopLevelAsync</c> darf daraus keine Abfrage mit einem SQL-Parameter je ID
/// machen (SQLite-Grenze 32.766), sondern fragt in Blöcken.
/// </summary>
public sealed class TopLevelTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Über der SQLite-Grenze von 32.766 Parametern, damit eine Abfrage in einem Stück sicher scheitert.</summary>
    private const int UnknownIds = 40_000;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task TopLevel_with_more_ids_than_sql_parameters_returns_the_top_level_items(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var other = await host.CreateLibraryAsync("Other", ItemHost.Shows, host.Folder("other"));
        var show = await host.AddItemAsync(library.Id, VideoKinds.Show, "Show");
        var season = await host.AddItemAsync(library.Id, VideoKinds.Season, "Season 1", show.Id, index: 1);
        var episode = await host.AddItemAsync(library.Id, VideoKinds.Episode, "Episode 1", season.Id, index: 1);
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Movie");
        var removed = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Removed", removedAt: DateTimeOffset.UtcNow);
        var foreign = await host.AddItemAsync(other.Id, VideoKinds.Movie, "Foreign");

        // Bekannte IDs mitten und am Ende, damit sie in verschiedenen Blöcken liegen.
        var ids = Enumerable.Range(0, UnknownIds).Select(_ => Guid.CreateVersion7()).ToList();
        ids.Insert(UnknownIds / 2, episode.Id);
        ids.Insert(1, movie.Id);
        ids.AddRange([removed.Id, foreign.Id, episode.Id]);

        await using var db = await host.ContextAsync();
        var withRemoved = await MetadataRefreshJobHandler.TopLevelAsync(db, library.Id, ids, includeRemoved: true, Ct);
        var withoutRemoved = await MetadataRefreshJobHandler.TopLevelAsync(db, library.Id, ids, includeRemoved: false, Ct);

        Assert.Equal(new[] { show.Id, movie.Id, removed.Id }.Order(), withRemoved.Order());
        Assert.Equal(new[] { show.Id, movie.Id }.Order(), withoutRemoved.Order());
    }
}
