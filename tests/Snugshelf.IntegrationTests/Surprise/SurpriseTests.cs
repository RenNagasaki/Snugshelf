using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Home;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Surprise;

namespace Snugshelf.IntegrationTests.Surprise;

/// <summary>"Ueberrasch mich" (<c>GET /surprise</c>, D155): candidates per filter, visibility, seeded pick, 204 and 400. Both providers.</summary>
public sealed class SurpriseTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TimeSpan Min(int minutes) => TimeSpan.FromMinutes(minutes);

    private sealed record World(Guid User, Guid Movies, Guid Shows, Guid Hidden, Dictionary<string, Guid> Ids)
    {
        public Guid[] Of(params string[] names) => [.. names.Select(n => Ids[n]).Order()];
    }

    /// <summary>
    /// Movies: Drama (Drama, 8.0, 12, 95 min), Comedy (Comedy, 6.0, 6, no runtime but a 130 min version), Watched (Drama,
    /// no rating, no age, 85 min, watched by the user), Adult (Drama, 9.0, 18, 90 min; the user's limit is 16, unrated shown), Gone (removed).
    /// Shows: Sitcom (Drama, 7.5, 12, episodes 22/23/90 min, median 23), Epic (Comedy, 5.0, 16, episodes 45 min and one
    /// without runtime with a 50 min version; one of them watched), Empty (only a season). Hidden library: Secret.
    /// </summary>
    private static async Task<World> SeedAsync(ItemHost host)
    {
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var hidden = await host.CreateLibraryAsync("Hidden", ItemHost.Movies, host.Folder("hidden"));
        var ids = new Dictionary<string, Guid>();
        async Task<Guid> Add(Guid library, SeedItem seed, string? name = null)
        {
            var id = (await BrowseSeed.AddAsync(host, library, seed))[0].Id;
            ids[name ?? seed.Title] = id;
            return id;
        }

        var drama = await Add(movies.Id, new SeedItem("Drama", Rating: 80, AgeRating: 12, Genres: ["Drama"]));
        var comedy = await Add(movies.Id, new SeedItem("Comedy", Rating: 60, AgeRating: 6, Genres: ["Comedy"]));
        var watched = await Add(movies.Id, new SeedItem("Watched", Genres: ["Drama"]));
        var adult = await Add(movies.Id, new SeedItem("Adult", Rating: 90, AgeRating: 18, Genres: ["Drama"]));
        await Add(movies.Id, new SeedItem("Gone", Rating: 90, AgeRating: 0, RemovedAt: DateTimeOffset.UtcNow));

        var sitcom = await Add(shows.Id, new SeedItem("Sitcom", VideoKinds.Show, Rating: 75, AgeRating: 12, Genres: ["Drama"]));
        var sitcomSeason = await Add(shows.Id, new SeedItem("S1", VideoKinds.Season, ParentId: sitcom, Index: 1, AgeRating: 12), "Sitcom S1");
        var e1 = await Add(shows.Id, new SeedItem("E1", VideoKinds.Episode, ParentId: sitcomSeason, Index: 1, AgeRating: 12), "Sitcom E1");
        var e2 = await Add(shows.Id, new SeedItem("E2", VideoKinds.Episode, ParentId: sitcomSeason, Index: 2, AgeRating: 12), "Sitcom E2");
        var e3 = await Add(shows.Id, new SeedItem("E3", VideoKinds.Episode, ParentId: sitcomSeason, Index: 3, AgeRating: 12), "Sitcom E3");

        var epic = await Add(shows.Id, new SeedItem("Epic", VideoKinds.Show, Rating: 50, AgeRating: 16, Genres: ["Comedy"]));
        var epicSeason = await Add(shows.Id, new SeedItem("S1", VideoKinds.Season, ParentId: epic, Index: 1, AgeRating: 16), "Epic S1");
        var x1 = await Add(shows.Id, new SeedItem("X1", VideoKinds.Episode, ParentId: epicSeason, Index: 1, AgeRating: 16), "Epic X1");
        var x2 = await Add(shows.Id, new SeedItem("X2", VideoKinds.Episode, ParentId: epicSeason, Index: 2, AgeRating: 16), "Epic X2");

        var empty = await Add(shows.Id, new SeedItem("Empty", VideoKinds.Show, Rating: 90, AgeRating: 0));
        await Add(shows.Id, new SeedItem("S1", VideoKinds.Season, ParentId: empty, Index: 1, AgeRating: 0), "Empty S1");

        await Add(hidden.Id, new SeedItem("Secret", Rating: 90, AgeRating: 0));

        await using (var db = await host.ContextAsync())
        {
            var runtimes = new Dictionary<Guid, TimeSpan>
            {
                [drama] = Min(95), [watched] = Min(85), [adult] = Min(90), [e1] = Min(22), [e2] = Min(23), [e3] = Min(90), [x1] = Min(45),
            };
            foreach (var item in await db.Items.Where(i => runtimes.Keys.Contains(i.Id)).ToListAsync(Ct))
                item.Runtime = runtimes[item.Id];
            db.MediaVersions.Add(new MediaVersion { ItemId = comedy, Runtime = Min(130) });
            db.MediaVersions.Add(new MediaVersion { ItemId = comedy, Runtime = Min(100) });
            db.MediaVersions.Add(new MediaVersion { ItemId = x2, Runtime = Min(50) });
            db.MediaVersions.Add(new MediaVersion { ItemId = drama, Runtime = Min(200), RemovedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(Ct);
        }

        var user = await BrowseSeed.UserAsync(host, movies.Id, shows.Id);
        await using (var db = await host.ContextAsync())
            await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(u => u.SetProperty(x => x.MaxAge, 16).SetProperty(x => x.UnratedPolicy, UnratedPolicy.Show), Ct);
        BrowseSeed.InvalidateVisibility(host);
        await BrowseSeed.StateAsync(host, user, watched, watched: true);
        await BrowseSeed.StateAsync(host, user, x1, watched: true);
        return new World(user, movies.Id, shows.Id, hidden.Id, ids);
    }

    private static async Task<Guid[]> CandidatesAsync(ItemHost host, Guid user, SurpriseFilter filter)
    {
        var viewer = await host.Host.Services.GetRequiredService<ItemService>().ViewerAsync(user, isAdmin: false, Ct);
        Assert.NotNull(viewer);
        return [.. (await host.Host.Services.GetRequiredService<SurpriseService>().CandidatesAsync(viewer, filter, Ct)).Order()];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_filter_narrows_the_visible_candidates(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var w = await SeedAsync(host);

        Assert.Equal(w.Of("Drama", "Comedy", "Watched", "Sitcom", "Epic"), await CandidatesAsync(host, w.User, new SurpriseFilter()));
        Assert.Equal(w.Of("Drama", "Comedy", "Watched"), await CandidatesAsync(host, w.User, new SurpriseFilter(LibraryId: w.Movies)));
        Assert.Equal(w.Of("Sitcom", "Epic"), await CandidatesAsync(host, w.User, new SurpriseFilter(LibraryId: w.Shows)));
        Assert.Equal(w.Of("Drama", "Watched", "Sitcom"), await CandidatesAsync(host, w.User, new SurpriseFilter(Genre: "drama")));
        Assert.Equal(w.Of("Drama", "Comedy", "Sitcom", "Epic"), await CandidatesAsync(host, w.User, new SurpriseFilter(Unwatched: true)));
        Assert.Equal(w.Of("Drama", "Comedy", "Sitcom"), await CandidatesAsync(host, w.User, new SurpriseFilter(MinRating: 6)));
        Assert.Equal(w.Of("Drama", "Sitcom"), await CandidatesAsync(host, w.User, new SurpriseFilter(MinRating: 7.5)));
        Assert.Equal(w.Of("Drama", "Comedy", "Sitcom"), await CandidatesAsync(host, w.User, new SurpriseFilter(MaxAgeRating: 12)));
        Assert.Equal(w.Of("Comedy"), await CandidatesAsync(host, w.User, new SurpriseFilter(MaxAgeRating: 6)));
        Assert.Equal(w.Of("Comedy", "Epic"), await CandidatesAsync(host, w.User, new SurpriseFilter(Genre: "Comedy", Unwatched: true)));
        Assert.Empty(await CandidatesAsync(host, w.User, new SurpriseFilter(Genre: "Western")));
        Assert.Empty(await CandidatesAsync(host, w.User, new SurpriseFilter(LibraryId: w.Hidden)));
        Assert.Empty(await CandidatesAsync(host, w.User, new SurpriseFilter(LibraryId: Guid.NewGuid())));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Runtime_uses_the_movie_runtime_or_longest_version_and_the_episode_median(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var w = await SeedAsync(host);

        Assert.Empty(await CandidatesAsync(host, w.User, new SurpriseFilter(MaxRuntimeMinutes: 22)));
        Assert.Equal(w.Of("Sitcom"), await CandidatesAsync(host, w.User, new SurpriseFilter(MaxRuntimeMinutes: 23)));
        Assert.Equal(w.Of("Sitcom"), await CandidatesAsync(host, w.User, new SurpriseFilter(MaxRuntimeMinutes: 44)));
        Assert.Equal(w.Of("Sitcom", "Epic"), await CandidatesAsync(host, w.User, new SurpriseFilter(MaxRuntimeMinutes: 45)));
        Assert.Equal(w.Of("Watched", "Sitcom", "Epic"), await CandidatesAsync(host, w.User, new SurpriseFilter(MaxRuntimeMinutes: 85)));
        Assert.Equal(w.Of("Drama", "Watched", "Sitcom", "Epic"), await CandidatesAsync(host, w.User, new SurpriseFilter(MaxRuntimeMinutes: 129)));
        Assert.Equal(w.Of("Drama", "Comedy", "Watched", "Sitcom", "Epic"), await CandidatesAsync(host, w.User, new SurpriseFilter(MaxRuntimeMinutes: 130)));
        Assert.Equal(w.Of("Drama", "Sitcom"), await CandidatesAsync(host, w.User, new SurpriseFilter(Genre: "Drama", MaxRuntimeMinutes: 100, Unwatched: true)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_endpoint_returns_the_seeded_pick_as_a_card_or_204(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var w = await SeedAsync(host);
        var all = await CandidatesAsync(host, w.User, new SurpriseFilter());

        foreach (var seed in new[] { 1, 42, -7, int.MaxValue })
        {
            var card = await host.ReadAsync<ItemCard>(await host.SendAsync(HttpMethod.Get, $"/surprise?seed={seed}", userId: w.User));
            Assert.Equal(RandomPick.Take(all, 1, seed)[0], card.Id);
        }

        var only = await host.ReadAsync<ItemCard>(await host.SendAsync(HttpMethod.Get,
            $"/surprise?libraryId={w.Shows}&genre=Comedy&maxRuntime=60&maxAgeRating=16&unwatched=true&minRating=5", userId: w.User));
        Assert.Equal(w.Ids["Epic"], only.Id);
        Assert.Equal("Epic", only.Title);
        Assert.Equal(VideoKinds.Show, only.Kind);

        using var none = await host.SendAsync(HttpMethod.Get, "/surprise?genre=Comedy&minRating=9.5", userId: w.User);
        Assert.Equal(HttpStatusCode.NoContent, none.StatusCode);
        using var hidden = await host.SendAsync(HttpMethod.Get, $"/surprise?libraryId={w.Hidden}", userId: w.User);
        Assert.Equal(HttpStatusCode.NoContent, hidden.StatusCode);

        var admin = await host.ReadAsync<ItemCard>(await host.SendAsync(HttpMethod.Get, $"/surprise?libraryId={w.Hidden}"));
        Assert.Equal(w.Ids["Secret"], admin.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Values_out_of_range_are_400_with_a_code(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        foreach (var query in new[] { "maxRuntime=0", "maxRuntime=1441", "maxAgeRating=7", "minRating=-1", "minRating=10.5" })
        {
            using var response = await host.SendAsync(HttpMethod.Get, "/surprise?" + query);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("item.field_invalid", await ItemHost.CodeAsync(response));
        }
        using var wrongType = await host.SendAsync(HttpMethod.Get, "/surprise?maxRuntime=long");
        Assert.Equal(HttpStatusCode.BadRequest, wrongType.StatusCode);
    }
}
