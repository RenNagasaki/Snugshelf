using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Scanning.Probing;
using Snugshelf.Data.Cleanup;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Sync;

/// <summary>
/// Delta sync (D157 (1) to (3), work package criteria 1 and 2) on both providers: <c>updatedSince</c> returns exactly the
/// items whose card changed for the caller, the stamps come from the commit clock, the sync point header is server time
/// minus 60 s and leaves body and <c>ETag</c> alone.
/// </summary>
public sealed class DeltaSyncTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Delta_returns_exactly_the_items_whose_card_changed_for_the_caller(DatabaseKind kind)
    {
        await using var rig = await SyncRig.StartAsync(kind, postgres);
        var host = rig.Host;
        var movies = await host.CreateLibraryAsync("Movies", LibraryTypeNames.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("Shows", LibraryTypeNames.Shows, host.Folder("shows"));
        var m = await BrowseSeed.AddAsync(host, movies.Id,
            new SeedItem("Patched"), new SeedItem("Untouched"), new SeedItem("Watched"), new SeedItem("Bens favorite"), new SeedItem("Candidate"),
            new SeedItem("Rated"), new SeedItem("Favorite"), new SeedItem("Watchlisted"), new SeedItem("Resumed"));
        var (patched, untouched, watched, bens, candidate, rated, favorite, watchlisted, resumed) = (m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8]);
        var showRows = await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("Show", VideoKinds.Show), new SeedItem("Renamed", VideoKinds.Show));
        var (show, renamed) = (showRows[0], showRows[1]);
        var seasons = await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("Season 1", VideoKinds.Season, ParentId: show.Id, Index: 1),
            new SeedItem("Season 1", VideoKinds.Season, ParentId: renamed.Id, Index: 1));
        var episodes = await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("E1", VideoKinds.Episode, ParentId: seasons[0].Id, Index: 1),
            new SeedItem("E2", VideoKinds.Episode, ParentId: seasons[0].Id, Index: 2), new SeedItem("R1", VideoKinds.Episode, ParentId: seasons[1].Id, Index: 1));
        var anna = await BrowseSeed.UserAsync(host, movies.Id, shows.Id);
        var ben = await BrowseSeed.UserAsync(host, movies.Id, shows.Id);

        rig.Time.Advance(TimeSpan.FromMinutes(2));
        var since = await rig.SyncPointAsync(anna);
        var benSince = await rig.SyncPointAsync(ben);
        Assert.Equal(SyncRig.Start + TimeSpan.FromMinutes(1), since);
        rig.Time.Advance(TimeSpan.FromSeconds(1));

        await rig.PatchItemAsync(patched.Id, new { summary = "New summary" });
        await rig.PutStateAsync(anna, watched.Id, new { watched = true });
        await rig.PutStateAsync(ben, bens.Id, new { favorite = true });
        await rig.PutStateAsync(anna, rated.Id, new { rating = 80 });
        await rig.PutStateAsync(anna, favorite.Id, new { favorite = true });
        await rig.PutStateAsync(anna, watchlisted.Id, new { watchlist = true });
        await rig.PutStateAsync(anna, episodes[0].Id, new { watched = true });
        await rig.PatchItemAsync(renamed.Id, new { title = "Renamed show" });
        await using (var db = await host.ContextAsync())
        {
            // Progress as the progress sink saves it, and a cleanup candidate as the candidate writers save it.
            db.UserItemStates.Add(new UserItemState { UserId = anna, ItemId = resumed.Id, PositionTicks = TimeSpan.FromMinutes(5).Ticks });
            var now = rig.Time.GetUtcNow();
            db.CleanupCandidates.Add(new CleanupCandidate
            {
                ItemId = candidate.Id, LibraryId = movies.Id, DeleteAt = now.AddDays(7), Action = CleanupAction.MoveToTrash, CreatedAt = now, ChangedAt = now,
            });
            await db.SaveChangesAsync(Ct);
        }

        var delta = await rig.ItemsAsync(anna, since);
        Assert.Equal(HttpStatusCode.OK, delta.Status);
        Assert.Equal(new[]
        {
            patched.Id, watched.Id, candidate.Id, rated.Id, favorite.Id, watchlisted.Id, resumed.Id,
            show.Id, seasons[0].Id, episodes[0].Id, renamed.Id, seasons[1].Id, episodes[2].Id,
        }.Order(), delta.Ids.Order());
        Assert.DoesNotContain(untouched.Id, delta.Ids);
        Assert.DoesNotContain(bens.Id, delta.Ids);
        Assert.DoesNotContain(episodes[1].Id, delta.Ids);

        var benDelta = await rig.ItemsAsync(ben, benSince);
        Assert.Equal(new[] { patched.Id, bens.Id, candidate.Id, renamed.Id, seasons[1].Id, episodes[2].Id }.Order(), benDelta.Ids.Order());

        Assert.Equal([episodes[0].Id], (await rig.ItemsAsync(anna, since, "&kind=episode&libraryId=" + shows.Id + "&parentId=" + seasons[0].Id)).Ids);
        Assert.Equal([seasons[0].Id], (await rig.ChildrenAsync(show.Id, anna, since)).Ids);
        Assert.Equal([episodes[0].Id], (await rig.ChildrenAsync(seasons[0].Id, anna, since)).Ids);
        Assert.Equal([episodes[2].Id], (await rig.ChildrenAsync(seasons[1].Id, anna, since)).Ids);
        Assert.Empty((await rig.ChildrenAsync(show.Id, ben, benSince)).Ids);
        Assert.Equal([episodes[0].Id, episodes[1].Id], (await rig.ChildrenAsync(seasons[0].Id, anna, null)).Ids);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_new_or_replaced_poster_moves_the_item_into_the_delta(DatabaseKind kind)
    {
        await using var rig = await SyncRig.StartAsync(kind, postgres);
        var host = rig.Host;
        var library = await host.CreateLibraryAsync("Movies", LibraryTypeNames.Movies, host.Folder("movies"));
        var m = await BrowseSeed.AddAsync(host, library.Id, new SeedItem("New poster"), new SeedItem("Replaced poster"), new SeedItem("Same"));
        Guid imageId;
        await using (var db = await host.ContextAsync())
        {
            var image = new ItemImage { ItemId = m[1].Id, Kind = ImageKind.Poster, Path = "a.jpg" };
            db.ItemImages.Add(image);
            await db.SaveChangesAsync(Ct);
            imageId = image.Id;
        }
        rig.Time.Advance(TimeSpan.FromMinutes(2));
        var since = await rig.SyncPointAsync(null);
        rig.Time.Advance(TimeSpan.FromSeconds(1));

        // The refresh tracks the item it writes images for; the item itself stays unchanged here.
        await using (var db = await host.ContextAsync())
        {
            var items = await db.Items.Where(i => i.LibraryId == library.Id).ToListAsync(Ct);
            db.ItemImages.Add(new ItemImage { ItemId = m[0].Id, Kind = ImageKind.Poster, Path = "b.jpg" });
            (await db.ItemImages.SingleAsync(i => i.Id == imageId, Ct)).Path = "c.jpg";
            await db.SaveChangesAsync(Ct);
            Assert.Equal(3, items.Count);
        }

        Assert.Equal(new[] { m[0].Id, m[1].Id }.Order(), (await rig.ItemsAsync(null, since)).Ids.Order());
        await using var check = await host.ContextAsync();
        var stamps = await check.Items.AsNoTracking().Where(i => i.LibraryId == library.Id).ToDictionaryAsync(i => i.Id, i => i.UpdatedAt, Ct);
        Assert.Equal(rig.Time.GetUtcNow(), stamps[m[0].Id]);
        Assert.Equal(rig.Time.GetUtcNow(), stamps[m[1].Id]);
        Assert.Equal(SyncRig.Start, stamps[m[2].Id]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Sync_point_is_server_time_minus_60_s_and_a_304_inside_the_image_window_carries_it(DatabaseKind kind)
    {
        await using var rig = await SyncRig.StartAsync(kind, postgres);
        var host = rig.Host;
        var library = await host.CreateLibraryAsync("Shows", LibraryTypeNames.Shows, host.Folder("shows"));
        var show = (await BrowseSeed.AddAsync(host, library.Id, new SeedItem("Show", VideoKinds.Show)))[0];
        await BrowseSeed.AddAsync(host, library.Id, new SeedItem("Season 1", VideoKinds.Season, ParentId: show.Id, Index: 1));
        await using (var db = await host.ContextAsync())
        {
            db.ItemImages.Add(new ItemImage { ItemId = show.Id, Kind = ImageKind.Poster, Path = "p.jpg" });
            await db.SaveChangesAsync(Ct);
        }
        var user = await BrowseSeed.UserAsync(host, library.Id);
        rig.Time.Advance(TimeSpan.FromMinutes(5));

        var first = await rig.ItemsAsync(user, null);
        var children = await rig.ChildrenAsync(show.Id, user, null);
        Assert.Equal(SyncRig.Start + TimeSpan.FromMinutes(4), first.SyncPoint);
        Assert.Equal(SyncRig.Start + TimeSpan.FromMinutes(4), children.SyncPoint);

        rig.Time.Advance(TimeSpan.FromMinutes(10).Add(TimeSpan.FromTicks(1234567)));
        var again = await rig.ItemsAsync(user, null, ifNoneMatch: first.ETag);
        Assert.Equal(HttpStatusCode.NotModified, again.Status);
        Assert.Equal(first.ETag, again.ETag);
        Assert.Equal(SyncRig.Start + TimeSpan.FromMinutes(14) + TimeSpan.FromTicks(1234560), again.SyncPoint);
        var childrenAgain = await rig.GetAsync($"/items/{show.Id}/children", user, children.ETag);
        Assert.Equal(HttpStatusCode.NotModified, childrenAgain.Status);
        Assert.Equal(again.SyncPoint, childrenAgain.SyncPoint);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_scan_whose_run_started_before_the_sync_point_reaches_the_next_delta(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("shows");
        ScanHarness.Write(root, "Show/Season 01/Show S01E01.mkv");
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Shows, root);
        await h.ScanAsync(library.Id);
        Guid show, season, first;
        await using (var db = await h.ContextAsync())
        {
            var items = await db.Items.AsNoTracking().Where(i => i.LibraryId == library.Id).ToListAsync(Ct);
            (show, season, first) = (items.Single(i => i.Kind == VideoKinds.Show).Id, items.Single(i => i.Kind == VideoKinds.Season).Id,
                items.Single(i => i.Kind == VideoKinds.Episode).Id);
        }
        using var client = h.Host.CreateClient();
        var admin = Guid.CreateVersion7();
        async Task<(HttpStatusCode Status, string Body, string? SyncPoint)> GetAsync(string url)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1" + url);
            request.Headers.Authorization = TestAuth.Admin(admin);
            using var response = await client.SendAsync(request, Ct);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct),
                response.Headers.TryGetValues("Snugshelf-Sync-Point", out var values) ? values.Single() : null);
        }

        // The run reads its clock first; while it probes the new file five minutes pass and a client finishes a walk.
        h.Time.Advance(TimeSpan.FromMinutes(1));
        var runStart = h.Time.GetUtcNow();
        string? syncPoint = null;
        h.Probe.Override = path =>
        {
            if (path.EndsWith("S01E02.mkv", StringComparison.Ordinal) && syncPoint is null)
            {
                h.Time.Advance(TimeSpan.FromMinutes(5));
                syncPoint = Task.Run(() => GetAsync("/items?limit=500")).GetAwaiter().GetResult().SyncPoint;
            }
            return new ProbeResult("mkv", 8_000_000, 1920, 1080, "SDR", TimeSpan.FromMinutes(42),
                [new ProbedStream(0, MediaStreamType.Video, "h264", null, null, null, true, false, Width: 1920, Height: 1080)]);
        };
        ScanHarness.Write(root, "Show/Season 01/Show S01E02.mkv");
        await h.ScanAsync(library.Id);
        Assert.Equal(SyncRig.Format(runStart + TimeSpan.FromMinutes(4)), syncPoint);

        var delta = await GetAsync("/items?limit=500&updatedSince=" + Uri.EscapeDataString(syncPoint!));
        Assert.Equal(HttpStatusCode.OK, delta.Status);
        Guid second;
        await using (var db = await h.ContextAsync())
            second = (await db.Items.AsNoTracking().SingleAsync(i => i.LibraryId == library.Id && i.Kind == VideoKinds.Episode && i.Id != first, Ct)).Id;
        foreach (var id in new[] { second, season, show })
            Assert.Contains(id.ToString(), delta.Body, StringComparison.Ordinal);
        var children = await GetAsync($"/items/{season}/children?updatedSince=" + Uri.EscapeDataString(syncPoint!));
        Assert.Contains(second.ToString(), children.Body, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Context_stamps_states_and_new_users_from_its_clock_and_leaves_unchanged_rows_alone(DatabaseKind kind)
    {
        await using var rig = await SyncRig.StartAsync(kind, postgres);
        var host = rig.Host;
        var library = await host.CreateLibraryAsync("Movies", LibraryTypeNames.Movies, host.Folder("movies"));
        var movie = (await BrowseSeed.AddAsync(host, library.Id, new SeedItem("Movie")))[0];
        rig.Time.Advance(TimeSpan.FromMinutes(3));
        var user = new User { Name = "Clara", NameKey = "CLARA", CreatedAt = SyncRig.Start, AccessChangedAt = SyncRig.Start };
        await using (var db = await host.ContextAsync())
        {
            db.Users.Add(user);
            db.UserItemStates.Add(new UserItemState { UserId = user.Id, ItemId = movie.Id, UpdatedAt = SyncRig.Start });
            await db.SaveChangesAsync(Ct);
        }
        var added = rig.Time.GetUtcNow();
        rig.Time.Advance(TimeSpan.FromMinutes(3));
        await using (var db = await host.ContextAsync())
        {
            var row = await db.Users.SingleAsync(u => u.Id == user.Id, Ct);
            row.Locale = "de";
            _ = await db.Items.SingleAsync(i => i.Id == movie.Id, Ct);
            await db.SaveChangesAsync(Ct);
        }

        await using var check = await host.ContextAsync();
        Assert.Equal(added, (await check.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id, Ct)).AccessChangedAt);
        Assert.Equal(added, (await check.UserItemStates.AsNoTracking().SingleAsync(s => s.UserId == user.Id, Ct)).UpdatedAt);
        Assert.Equal(SyncRig.Start, (await check.Items.AsNoTracking().SingleAsync(i => i.Id == movie.Id, Ct)).UpdatedAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_cleanup_run_that_commits_long_after_reading_its_clock_still_reaches_the_next_delta(DatabaseKind kind)
    {
        await using var rig = await SyncRig.StartAsync(kind, postgres);
        var host = rig.Host;
        var library = await host.CreateLibraryAsync("Movies", LibraryTypeNames.Movies, host.Folder("movies"));
        var m = await BrowseSeed.AddAsync(host, library.Id, new SeedItem("Created"), new SeedItem("Merged"), new SeedItem("Untouched"));
        var user = await BrowseSeed.UserAsync(host, library.Id);
        var brief = new CleanupRule { Name = "Short", NameKey = "SHORT", Action = CleanupAction.MoveToTrash, GraceDays = 3, CreatedAt = SyncRig.Start, ChangedAt = SyncRig.Start };
        var longer = new CleanupRule { Name = "Longer", NameKey = "LONGER", Action = CleanupAction.MoveToTrash, GraceDays = 10, CreatedAt = SyncRig.Start, ChangedAt = SyncRig.Start };
        var writer = host.Host.Services.GetRequiredService<ICleanupCandidates>();
        CleanupMatch Match(Item item) => new(item.Id, null, library.Id, item.Title, 1, [], []);
        await using (var db = await host.ContextAsync())
        {
            db.CleanupRules.AddRange(brief, longer);
            await db.SaveChangesAsync(Ct);
            await writer.CreateOrMergeAsync(db, brief, [Match(m[1])], rig.Time.GetUtcNow(), Ct);
            await db.SaveChangesAsync(Ct);
        }

        // Each run reads its clock, a client finishes a walk five minutes later, then the run commits.
        rig.Time.Advance(TimeSpan.FromMinutes(2));
        var runClock = rig.Time.GetUtcNow();
        rig.Time.Advance(TimeSpan.FromMinutes(5));
        var since = await rig.SyncPointAsync(user);
        Assert.True(since > runClock);
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        await using (var db = await host.ContextAsync())
        {
            await writer.CreateOrMergeAsync(db, brief, [Match(m[0])], runClock, Ct);
            await writer.CreateOrMergeAsync(db, longer, [Match(m[1])], runClock, Ct);
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(new[] { m[0].Id, m[1].Id }.Order(), (await rig.ItemsAsync(user, since)).Ids.Order());
        await using var check = await host.ContextAsync();
        var rows = await check.CleanupCandidates.AsNoTracking().ToDictionaryAsync(c => c.ItemId, Ct);
        Assert.Equal(rig.Time.GetUtcNow(), rows[m[0].Id].ChangedAt);
        Assert.Equal(rig.Time.GetUtcNow(), rows[m[1].Id].ChangedAt);
        Assert.Equal(runClock.AddDays(3), rows[m[0].Id].DeleteAt);
        Assert.Equal(SyncRig.Start.AddDays(10), rows[m[1].Id].DeleteAt);
        Assert.False(rows.ContainsKey(m[2].Id));
    }
}
