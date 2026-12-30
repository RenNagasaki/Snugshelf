using System.Net;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Requests;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Items;
using static Snugshelf.IntegrationTests.Addons.TmdbNfoUpgrade.TmdbNfoUpgradeHost;

namespace Snugshelf.IntegrationTests.Addons.TmdbNfoUpgrade;

/// <summary>
/// The table "Old and new" of the work package <c>2026-12-29-m8-tmdb-nfo-addons</c> with the real bundled packages on a
/// database of the image with the built-in TMDB and NFO code (<see cref="OldTmdbData"/>): upgrade, a queued job of the old
/// kind, rollback and the upgrade after it. Both providers.
/// </summary>
public sealed class TmdbNfoUpgradeTests(PostgresFixture postgres)
{
    /// <summary><c>AddonFixtures.StartAsync</c> adds the acting admin of each start.</summary>
    private const string AdminOfTheStart = "User -0 +1";

    private const string NoHandler = "jobs.no_handler";

    private static readonly string[] AllLoaded = ["snugshelf.nfo Loaded", "snugshelf.tmdb Loaded", "snugshelf.video Loaded", "snugshelf.youtube Loaded"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<int> OnlyStartAsync(ItemHost _) => Task.FromResult(0);

    private static async Task<int> RefreshAsync(ItemHost host)
    {
        await TmdbNfoUpgradeHost.RefreshAsync(host);
        return 0;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_upgrade_adds_only_the_two_addons_and_asks_nobody(DatabaseKind kind)
    {
        var (h, _) = await CreateOldAsync(kind, postgres);
        using var disposed = h;
        var before = await h.RowsAsync();

        await h.StartNewAsync(Start, OnlyStartAsync);

        Assert.Equal(["AddonState -0 +2", "SecurityAudit -0 +2", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(before));
        Assert.Equal(AllLoaded, await h.AddonStatesAsync());
        Assert.Empty(await h.NoticesAsync());
        Assert.Empty(h.Web.Requests);
        Assert.Empty(h.Mapping.Requests);
        h.AssertOldMappingFileUntouched();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Titles_wishes_requests_orderings_and_photos_answer_as_before_and_only_unknown_images_are_loaded(DatabaseKind kind)
    {
        var (h, old) = await CreateOldAsync(kind, postgres);
        using var disposed = h;

        await h.StartNewAsync(Start, async host =>
        {
            var before = await h.RowsAsync();
            Task<HttpResponseMessage> Get(string url) => host.SendAsync(HttpMethod.Get, url, userId: old.Reader);
            var heat = await host.ReadAsync<ItemView>(await Get($"/items/{UpgradeScene.Heat}"));
            var akira = await host.ReadAsync<ItemView>(await Get($"/items/{UpgradeScene.Akira}"));
            var episode = await host.ReadAsync<ItemView>(await Get($"/items/{UpgradeScene.DarkOne}"));
            var thrones = await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{UpgradeScene.Thrones}"));

            Assert.Equal(("Heat", "tmdb:949", "tt0113277"), (heat.Title, heat.CatalogueId.ToString(), heat.ExternalIds["imdb"]));
            Assert.Equal(("Akira (NFO)", "tmdb:149"), (akira.Title, akira.CatalogueId.ToString()));
            Assert.Equal(("Secrets", "1387341"), (episode.Title, episode.ExternalIds["tmdb"]));
            Assert.Equal("file", thrones.EpisodeOrdering);
            foreach (var library in new[] { UpgradeScene.Movies, UpgradeScene.Shows, UpgradeScene.GermanShows })
                Assert.Empty((await host.ReadAsync<ItemPage>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library}/unmatched"))).Items);

            var poster = Assert.Single(heat.Images, i => i.Kind == ImageKind.Poster);
            Assert.Equal($"\"{poster.Id:N}-poster-ff71fd2c53c30a12-1920-webp\"", await PictureAsync(host, poster.Url));
            var pacino = Assert.Single(heat.Credits!, c => c.Name == "Al Pacino");
            Assert.Equal($"\"{pacino.PersonId:N}-61606f11ff34ded3-1920-webp\"", await PictureAsync(host, pacino.PhotoUrl!));
            Assert.Empty(h.Web.Requests);

            var wishes = await host.ReadAsync<List<DiscoverEntry>>(await Get("/discover/watchlist"));
            Assert.Equal([("tmdb:66732", "Stranger Things", 2016), ("tmdb:550", "Fight Club", 1999)], wishes.Select(w => (w.CatalogueId.ToString(), w.Title, w.Year!.Value)));
            var requests = (await host.ReadAsync<RequestPage>(await Get("/requests"))).Items;
            Assert.Equal([("tmdb:66732", MediaRequestStatus.Pending, "1,2"), ("tmdb:550", MediaRequestStatus.Pending, "")],
                requests.Select(r => (r.CatalogueId.ToString(), r.Status, string.Join(',', r.Seasons ?? []))));
            Assert.Empty(h.Web.Requests);

            // Posters of titles that are not on the shelf were never kept: they pass through as before.
            Assert.Equal(UpgradeScene.Picture("stranger"), await BytesAsync(host, wishes[0].PosterUrl!));
            Assert.Equal(UpgradeScene.Picture("fight"), await BytesAsync(host, requests[1].PosterUrl!));
            Assert.Equal(["/t/p/w185/stranger.jpg", "/t/p/w185/fight.jpg"], h.Web.Requests);
            Assert.Empty((await h.RowsAsync()).ChangesSince(before));

            var guest = Assert.Single(episode.Credits!, c => c.Name == "Greta Guest");
            await PictureAsync(host, guest.PhotoUrl!);
            await PictureAsync(host, guest.PhotoUrl!);
            Assert.Equal(["/t/p/w185/stranger.jpg", "/t/p/w185/fight.jpg", "/t/p/h632/guest.jpg"], h.Web.Requests);
            Assert.Equal(["Person -1 +1"], (await h.RowsAsync()).ChangesSince(before));
            await using var context = await host.ContextAsync();
            Assert.Equal(OldTmdbData.GuestPhotoPath, (await context.People.AsNoTracking().SingleAsync(p => p.ProviderKey == "3001", Ct)).PhotoPath);
            return 0;
        });
        Assert.Equal(UpgradeScene.Picture("guest"), await File.ReadAllBytesAsync(UpgradeScene.CacheFile(h.Db, OldTmdbData.GuestPhotoPath), Ct));
    }

    /// <summary>The ETag of a served picture of the scene.</summary>
    private static async Task<string> PictureAsync(ItemHost host, string url)
    {
        using var response = await host.Client.GetAsync("/" + url, Ct);
        Assert.Equal((HttpStatusCode.OK, "image/webp"), (response.StatusCode, response.Content.Headers.ContentType?.MediaType));
        using var picture = SKBitmap.Decode(await response.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal((40, 60), (picture.Width, picture.Height));
        return response.Headers.ETag!.ToString();
    }

    private static async Task<byte[]> BytesAsync(ItemHost host, string url)
    {
        using var response = await host.Client.GetAsync("/" + url, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsByteArrayAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_refresh_after_the_upgrade_asks_what_the_previous_image_asked_and_changes_no_value(DatabaseKind kind)
    {
        var (h, _) = await CreateOldAsync(kind, postgres);
        using var disposed = h;
        await h.StartNewAsync(Start, OnlyStartAsync);
        var before = await h.RowsAsync();

        await h.StartNewAsync(Start.AddHours(1), RefreshAsync);

        Assert.Equal(OldTmdbData.KnownRequests, h.Web.Requests);
        Assert.Equal(OldTmdbData.Stored, await h.StoredAsync());
        // Every refresh writes UpdatedAt and Version of an item and its credits anew; no other table changes.
        Assert.Equal(["Credit -5 +5", "Item -12 +12", "Job -0 +3", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(before));
        Assert.Empty(await h.NoticesAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Titles_the_new_image_matches_first_are_asked_and_stored_exactly_as_by_the_previous_image(DatabaseKind kind)
    {
        using var h = await CreateAsync(kind, postgres);
        await UpgradeScene.AddScannedAsync(h.Db);

        await h.StartNewAsync(Start, RefreshAsync);

        Assert.Equal(OldTmdbData.FirstRequests, h.Web.Requests);
        Assert.Equal(OldTmdbData.Stored, await h.StoredAsync());
        Assert.Equal(UpgradeScene.Picture("pacino"), await File.ReadAllBytesAsync(UpgradeScene.CacheFile(h.Db, "people/61606f11ff34ded3"), Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_anime_mapping_is_loaded_again_two_minutes_after_the_upgrade_into_addon_rows_only(DatabaseKind kind)
    {
        var (h, _) = await CreateOldAsync(kind, postgres);
        using var disposed = h;
        await h.StartNewAsync(Start, OnlyStartAsync);
        var before = await h.RowsAsync();

        var job = await h.StartNewAsync(Start.AddHours(1), h.RunMappingTimerAsync);

        Assert.Equal("""{"mappings":3}""", job.Result);
        Assert.Equal([MappingPath], h.Mapping.Requests);
        Assert.Equal(MappingRows(Start.AddHours(1).AddMinutes(2)), await h.AddonRowsAsync());
        Assert.Equal(["AddonData -0 +17", "Job -0 +1", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(before));
        h.AssertOldMappingFileUntouched();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_queued_job_of_the_old_kind_fails_once_and_the_timer_of_the_addon_queues_its_own(DatabaseKind kind)
    {
        var (h, _) = await CreateOldAsync(kind, postgres);
        using var disposed = h;
        var queued = await OldTmdbData.QueueMappingAsync(h.Db, OldTmdbData.StoredAt);

        await h.StartNewAsync(Start, async host =>
        {
            Assert.Equal(NoHandler, (await host.WaitForJobAsync(queued, JobState.Failed)).Error);
            Assert.Empty(h.Mapping.Requests);
            return await h.RunMappingTimerAsync(host);
        });

        string[] jobs = [$"anime-mapping Failed {NoHandler}", "snugshelf.tmdb:anime-mapping Succeeded"];
        Assert.Equal(jobs, await h.JobsAsync());
        Assert.Equal([MappingPath], h.Mapping.Requests);
        Assert.Empty(await h.NoticesAsync());
        var before = await h.RowsAsync();

        await h.StartNewAsync(Start.AddHours(1), OnlyStartAsync);

        Assert.Equal(jobs, await h.JobsAsync());
        Assert.Equal([AdminOfTheStart], (await h.RowsAsync()).ChangesSince(before));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task After_a_rollback_every_row_of_the_previous_image_is_there_and_the_addon_rows_are_only_additional(DatabaseKind kind)
    {
        var (h, _) = await CreateOldAsync(kind, postgres);
        using var disposed = h;
        var before = await h.RowsAsync();
        await h.StartNewAsync(Start, async host =>
        {
            await TmdbNfoUpgradeHost.RefreshAsync(host);
            return await h.RunMappingTimerAsync(host);
        });
        // Core tables against the seed: only what a refresh of the previous image rewrites too, all else is added.
        var afterNew = await h.RowsAsync();
        Assert.Equal(["AddonData -0 +17", "AddonState -0 +2", "Credit -5 +5", "Item -12 +12", "Job -0 +4", "SecurityAudit -0 +2", AdminOfTheStart],
            afterNew.ChangesSince(before));
        Assert.Equal(OldTmdbData.Stored, await h.StoredAsync());
        var asked = h.Web.Requests.Count;
        Guid queued;
        await using (var context = h.Db.CreateContexts().CreateDbContext())
        {
            var job = new Job { Kind = "snugshelf.tmdb:anime-mapping", State = JobState.Queued, CreatedAt = Start.AddMinutes(30) };
            context.Jobs.Add(job);
            await context.SaveChangesAsync(Ct);
            queued = job.Id;
        }

        await h.StartPreviousAsync(Start.AddHours(1), async host =>
        {
            Assert.Equal(NoHandler, (await host.WaitForJobAsync(queued, JobState.Failed)).Error);
            return 0;
        });

        Assert.Equal(["AddonState -2 +2", "Job -0 +1", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(afterNew));
        Assert.Equal(["snugshelf.nfo Missing", "snugshelf.tmdb Missing", "snugshelf.video Loaded", "snugshelf.youtube Loaded"], await h.AddonStatesAsync());
        Assert.Equal(MappingRows(Start.AddMinutes(2)), await h.AddonRowsAsync());
        Assert.Equal(OldTmdbData.Stored, await h.StoredAsync());
        Assert.Equal(asked, h.Web.Requests.Count);
        Assert.Empty(await h.NoticesAsync());
        h.AssertOldMappingFileUntouched();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_upgrade_after_a_rollback_works_like_the_first_one(DatabaseKind kind)
    {
        var (h, _) = await CreateOldAsync(kind, postgres);
        using var disposed = h;
        await h.StartNewAsync(Start, h.RunMappingTimerAsync);
        await h.StartPreviousAsync(Start.AddHours(1), OnlyStartAsync);
        // The previous image queued its own job again before it stopped.
        var queued = await OldTmdbData.QueueMappingAsync(h.Db, Start.AddDays(2));
        var before = await h.RowsAsync();
        var again = Start.AddDays(2).AddHours(1);

        await h.StartNewAsync(again, async host =>
        {
            Assert.Equal(NoHandler, (await host.WaitForJobAsync(queued, JobState.Failed)).Error);
            Assert.Empty(h.Web.Requests);
            return 0;
        });

        var upgraded = await h.RowsAsync();
        Assert.Equal(["AddonState -2 +2", "Job -1 +1", "SecurityAudit -0 +2", AdminOfTheStart], upgraded.ChangesSince(before));
        Assert.Equal(AllLoaded, await h.AddonStatesAsync());
        Assert.Equal(MappingRows(Start.AddMinutes(2)), await h.AddonRowsAsync());

        await h.StartNewAsync(again.AddHours(1), async host =>
        {
            await TmdbNfoUpgradeHost.RefreshAsync(host);
            return await h.RunMappingTimerAsync(host);
        });

        Assert.Equal(OldTmdbData.KnownRequests, h.Web.Requests);
        Assert.Equal(OldTmdbData.Stored, await h.StoredAsync());
        Assert.Equal([MappingPath, MappingPath], h.Mapping.Requests);
        Assert.Equal(MappingRows(again.AddHours(1).AddMinutes(2)), await h.AddonRowsAsync());
        Assert.Equal(["AddonData -17 +17", "Credit -5 +5", "Item -12 +12", "Job -0 +4", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(upgraded));
        Assert.Empty(await h.NoticesAsync());
        h.AssertOldMappingFileUntouched();
    }
}
