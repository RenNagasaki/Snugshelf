using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.LiveTv;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Addons.Registries;
using ClipsType = Snugshelf.Addons.Video.ClipsType;
using MoviesType = Snugshelf.Addons.Video.MoviesType;

namespace Snugshelf.IntegrationTests.LiveTv;

/// <summary>The one clip filter (LIVE_TV "Wave 0b additions", wave 0c item): kind, removal, library and tag. Both providers.</summary>
public sealed class ClipQueriesTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T0 = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static Item NewItem(Guid libraryId, ItemKind kind, string title, DateTimeOffset? removedAt = null) => new()
    {
        LibraryId = libraryId, Kind = kind, Title = title, SortTitle = title, AddedAt = T0, CreatedAt = T0, UpdatedAt = T0, RemovedAt = removedAt,
    };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Matching_filters_by_kind_removal_library_and_exact_tag(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        await new DatabaseMigrator(contexts, TimeProvider.System).MigrateAsync(Ct);

        var ads = new Library { Name = "Ads", Type = "clips", CreatedAt = T0 };
        var idents = new Library { Name = "Idents", Type = "clips", CreatedAt = T0 };
        var movies = new Library { Name = "Movies", Type = "movies", CreatedAt = T0 };
        var cola = NewItem(ads.Id, VideoKinds.Clip, "Cola");
        var car = NewItem(ads.Id, VideoKinds.Clip, "Car");
        var removed = NewItem(ads.Id, VideoKinds.Clip, "Removed", T0);
        var logo = NewItem(idents.Id, VideoKinds.Clip, "Logo");
        var movie = NewItem(movies.Id, VideoKinds.Movie, "Movie");
        await using (var db = contexts.CreateDbContext())
        {
            db.Libraries.AddRange(ads, idents, movies);
            db.Items.AddRange(cola, car, removed, logo, movie);
            db.ClipTags.AddRange(
                new ClipTag { ItemId = cola.Id, Tag = "night owl", Source = ClipTagSource.Folder },
                new ClipTag { ItemId = car.Id, Tag = "night", Source = ClipTagSource.Manual },
                new ClipTag { ItemId = removed.Id, Tag = "night owl", Source = ClipTagSource.Folder },
                new ClipTag { ItemId = logo.Id, Tag = "night owl", Source = ClipTagSource.Manual },
                new ClipTag { ItemId = movie.Id, Tag = "night owl", Source = ClipTagSource.Manual });
            await db.SaveChangesAsync(Ct);
        }

        await using var read = contexts.CreateDbContext();
        var items = read.VisibleItemsFor(ItemViewer.Admin(Guid.Empty));
        var kinds = new ItemKindRegistry([ContractLibraryTypes.BuiltIn(new MoviesType()), ContractLibraryTypes.BuiltIn(new ClipsType())]);
        async Task<string[]> TitlesAsync(Guid? libraryId, string? tag) =>
            [.. (await ClipQueries.Matching(items, read.ClipTags, kinds, libraryId, tag).Select(i => i.Title).ToListAsync(Ct)).Order(StringComparer.Ordinal)];

        Assert.Equal(["Car", "Cola", "Logo"], await TitlesAsync(null, null));
        Assert.Equal(["Car", "Cola"], await TitlesAsync(ads.Id, null));
        Assert.Equal(["Cola", "Logo"], await TitlesAsync(null, "night owl"));
        Assert.Equal(["Cola"], await TitlesAsync(ads.Id, "night owl"));
        Assert.Equal(["Car"], await TitlesAsync(null, "night"));
        Assert.Empty(await TitlesAsync(movies.Id, null));
        Assert.Empty(await TitlesAsync(null, "Night Owl"));
    }
}
