using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.YouTube;
using static Snugshelf.IntegrationTests.Addons.YouTubeUpgrade.YouTubeUpgradeHost;
using static Snugshelf.IntegrationTests.Backup.BackupTestSupport;
using static Snugshelf.IntegrationTests.YouTube.YouTubeHosts;

namespace Snugshelf.IntegrationTests.Addons.YouTubeUpgrade;

/// <summary>
/// The matrix "Old and new" of the work package <c>2026-12-29-m8-youtube-addon</c> with the real package of
/// <c>snugshelf.youtube</c> on a database of the image with the built-in code (<see cref="OldYouTubeData"/>): upgrade, second
/// start, rollback, forward again and restore. Both providers.
/// </summary>
/// <remarks>
/// The previous image is this server with an empty bundle: what it would read is <see cref="OldImageView"/>, what it would
/// write the tests write in its place.
/// </remarks>
public sealed class YouTubeUpgradeTests(PostgresFixture postgres)
{
    /// <summary><c>AddonFixtures.StartAsync</c> adds the acting admin of each start.</summary>
    private const string AdminOfTheStart = "User -0 +1";

    private const string OtherClient = "client-2.apps.example";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IReadOnlyList<(string, bool)> Bells(bool a, bool b) => [(ChannelA, a), (ChannelB, b)];

    private static async Task<List<string>> OffAsync(ItemHost host, Guid user)
    {
        var prefs = await host.ReadAsync<JsonElement>(await host.SendAsync(HttpMethod.Get, "/users/me/notification-prefs", userId: user));
        return [.. prefs.GetProperty("off").EnumerateArray().Select(e => e.GetString()!)];
    }

    private static async Task<(string State, string? Reason)> StateOfAsync(ItemHost host, Guid user)
    {
        var account = await AccountAsync(host, user);
        return (account.State, account.Reason);
    }

    private static string Sorted(string form) => string.Join('&', form.Split('&').Select(Uri.UnescapeDataString).Order(StringComparer.Ordinal));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_upgrade_copies_and_the_links_work_with_the_old_token(DatabaseKind kind)
    {
        var (h, old) = await CreateOldAsync(kind, postgres);
        using var _ = h;
        var before = await h.RowsAsync();

        await h.StartNewAsync();

        // Four rows of the linked user, two each of the broken and the second one, the client and four secrets.
        Assert.Equal(["AddonData -0 +13", "AddonState -0 +1", "Job -1 +1", "SecurityAudit -0 +1", "User -1 +2", "UserNotification -2 +2"],
            (await h.RowsAsync()).ChangesSince(before));
        Assert.Equal((AddonStatus.Loaded, 1), ((await h.StateAsync()).Status, (await h.StateAsync()).StoreSchemaVersion));

        h.Fake.ClearCalls();
        await h.StartNewAsync(async host =>
        {
            Assert.Equal(new AccountAnswer(true, LinkStates.Active, null, "Mein Kanal", OldYouTubeData.SeededAt.AddDays(-15)), await AccountAsync(host, old.Linked));
            Assert.Equal((LinkStates.NeedsRelink, YouTubeCodes.GrantRevoked), await StateOfAsync(host, old.Broken));
            Assert.Equal((LinkStates.Active, null), await StateOfAsync(host, old.Second));
            Assert.Equal((LinkStates.None, null), await StateOfAsync(host, old.Unlinked));
            Assert.Equal(["snugshelf.youtube:video"], await OffAsync(host, old.Second));

            Assert.Equal(Bells(true, false), await BellsAsync(host, old, old.Linked));
            var videos = (await host.ReadAsync<FeedPageAnswer>(await SendAsync(host, old, HttpMethod.Get, "/videos", old.Linked))).Items;
            Assert.Equal([("AAAAAAAAAA1", true, null), ("BBBBBBBBBB1", false, 90)],
                videos.Select(v => (v.VideoId, v.Watched, v.PositionSeconds)).OrderBy(v => v.VideoId, StringComparer.Ordinal));
            return 0;
        });
        var token = Assert.Single(h.Fake.Calls, c => c.Url == FakeYouTube.TokenUrl);
        Assert.Equal($"client_id={FakeYouTube.ClientId}&client_secret={FakeYouTube.ClientSecret}&grant_type=refresh_token&refresh_token={OldYouTubeData.LinkedToken}",
            Sorted(token.Body!));

        // The copied seen ids, mutes and switches decide what notifies: one new video of the linked user.
        h.Fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA2", "Neu", h.Now.AddMinutes(-40)), ("AAAAAAAAAA1", "Regal", OldYouTubeData.SeededAt.AddHours(-3)));
        h.Fake.Feed(ChannelB, "Garten", null, ("BBBBBBBBBB2", "Neu", h.Now.AddMinutes(-40)), ("BBBBBBBBBB1", "Beet", OldYouTubeData.SeededAt.AddHours(-3)));
        h.Fake.Videos["AAAAAAAAAA1"] = new FakeYouTube.Video("Regal", ChannelA, "Werkstatt", OldYouTubeData.SeededAt.AddHours(-3));
        h.Fake.Videos["AAAAAAAAAA2"] = new FakeYouTube.Video("Neu", ChannelA, "Werkstatt", h.Now.AddMinutes(-40));
        h.Fake.Videos["BBBBBBBBBB1"] = new FakeYouTube.Video("Beet", ChannelB, "Garten", OldYouTubeData.SeededAt.AddHours(-3));
        await h.StartNewAsync(async host =>
        {
            h.Fake.RefreshToken = OldYouTubeData.SecondToken;
            Assert.Equal(Bells(true, true), await BellsAsync(host, old, old.Second));
            h.Fake.RefreshToken = OldYouTubeData.LinkedToken;

            var counters = await YouTubeBackend.RunFeedsAsync(host);

            Assert.Equal((2L, 0L, 0L, 5L, 1L),
                (counters["links"], counters["skipped"], counters["failed"], counters["new-videos"], counters["notifications"]));
            Assert.Equal([("AAAAAAAAAA1", false), ("AAAAAAAAAA2", false), ("BBBBBBBBBB1", true)],
                (await BoxAsync(host, old.Linked)).Items.Select(n => (n.Details["videoId"], n.Read)).Order());
            Assert.Empty((await BoxAsync(host, old.Second)).Items);
            return 0;
        });
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_second_start_copies_nothing_and_changes_no_row(DatabaseKind kind)
    {
        var (h, old) = await CreateOldAsync(kind, postgres);
        using var _ = h;
        await h.StartNewAsync(async host =>
        {
            await OkAsync(SendAsync(host, old, HttpMethod.Put, $"/channels/{ChannelB}/bell", old.Linked, new { on = true }));
            await OkAsync(SendAsync(host, old, HttpMethod.Put, $"/channels/{ChannelA}/bell", old.Linked, new { on = false }));
            return 0;
        });
        var before = await h.RowsAsync();

        var bells = await h.StartNewAsync(host => BellsAsync(host, old, old.Linked));

        Assert.Equal(Bells(false, true), bells);
        Assert.Equal([AdminOfTheStart], (await h.RowsAsync()).ChangesSince(before));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_previous_image_finds_its_rows_as_of_the_upgrade_without_users_who_unlinked_relinked_or_left(DatabaseKind kind)
    {
        var (h, old) = await CreateOldAsync(kind, postgres);
        using var _ = h;
        var leaving = await h.StartPreviousAsync(OldYouTubeData.SeedLeavingAsync);
        await h.StartNewAsync(async host =>
        {
            await OkAsync(SendAsync(host, old, HttpMethod.Put, $"/channels/{ChannelA}/bell", old.Linked, new { on = false }));
            await OkAsync(SendAsync(host, old, HttpMethod.Put, "/videos/BBBBBBBBBB1/state", old.Linked, new { watched = true }));
            await OkAsync(host.SendAsync(HttpMethod.Delete, "/youtube/account", userId: old.Second));
            await OkAsync(host.SendAsync(HttpMethod.Delete, $"/users/{leaving}"));
            Assert.Equal("/account/youtube", await LinkAsync(host, old.Broken));
            Assert.Equal("/account/youtube", await LinkAsync(host, old.Unlinked));
            await YouTubeBackend.RunRetentionAsync(host);
            await ConfigureClientAsync(host, OtherClient);
            return 0;
        });
        var watchedAt = h.Now;
        var states = await h.StatesAsync();
        var before = await h.RowsAsync();

        var view = await h.StartPreviousAsync(OldImageView.ReadAsync);

        Assert.Equal((FakeYouTube.ClientId, FakeYouTube.ClientSecret), (view.ClientId, view.ClientSecret));
        Assert.Equal([new OldLink(old.Linked, "active", null, "Mein Kanal", FakeYouTube.ClientId, OldYouTubeData.LinkedToken)], view.Links);
        Assert.Equal([new StoredMute(old.Linked, ChannelB)], view.Mutes);
        Assert.Equal([(old.Linked, "AAAAAAAAAA1"), (old.Linked, "BBBBBBBBBB1")], view.Seen);
        Assert.Equal(0, view.Notifications);
        await using (var db = h.Db.CreateContexts().CreateDbContext())
        {
            Assert.Equal("""{"off":["youtube-video","snugshelf.youtube:video"]}""",
                await db.Users.Where(u => u.Id == old.Second).Select(u => u.NotificationPrefs).SingleAsync(Ct));
        }
        Assert.Equal(["AddonState -1 +1", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(before));
        Assert.Equal(states, await h.StatesAsync());
        Assert.Equal([$"{old.Linked} AAAAAAAAAA1 {OldYouTubeData.SeededAt.AddDays(-1):O} ", $"{old.Linked} BBBBBBBBBB1 {watchedAt:O} 90"], states);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task After_a_rollback_the_new_image_goes_on_with_its_store_from_before(DatabaseKind kind)
    {
        var (h, old) = await CreateOldAsync(kind, postgres);
        using var _ = h;
        await h.StartNewAsync(async host =>
        {
            await OkAsync(SendAsync(host, old, HttpMethod.Put, $"/channels/{ChannelB}/bell", old.Linked, new { on = true }));
            await OkAsync(SendAsync(host, old, HttpMethod.Put, $"/channels/{ChannelA}/bell", old.Linked, new { on = false }));
            return 0;
        });
        var store = await h.StoreAsync();
        var job = await h.StartPreviousAsync(host => UsePreviousImageAsync(host, old));
        var states = await h.StatesAsync();
        var before = await h.RowsAsync();

        var ended = await h.StartNewAsync(host => host.WaitForJobAsync(job, JobState.Failed));

        Assert.Equal("jobs.no_handler", ended.Error);
        Assert.Equal(["AddonState -1 +1", "Job -1 +1", "SecurityAudit -0 +1", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(before));
        Assert.Equal(store, await h.StoreAsync());
        Assert.Equal(states, await h.StatesAsync());

        await h.StartNewAsync(async host =>
        {
            Assert.Equal(Bells(false, true), await BellsAsync(host, old, old.Linked));
            Assert.Equal((LinkStates.Active, null), await StateOfAsync(host, old.Second));
            Assert.Equal((HttpStatusCode.Conflict, YouTubeCodes.NeedsRelink), await ProblemAsync(SendAsync(host, old, HttpMethod.Get, "/channels", old.Second)));
            Assert.Equal((LinkStates.NeedsRelink, YouTubeCodes.GrantRevoked), await StateOfAsync(host, old.Second));
            Assert.Equal(new AccountAnswer(true, LinkStates.None, null, null, null), await AccountAsync(host, old.Unlinked));

            var evening = await OldImageView.ReadAsync(host);
            Assert.Equal(new[] { old.Linked, old.Broken, old.Unlinked }.Order(), evening.Links.Select(l => l.UserId));
            Assert.Equal(2, evening.Notifications);
            await YouTubeBackend.RunRetentionAsync(host);
            var morning = await OldImageView.ReadAsync(host);
            Assert.Equal(new[] { old.Linked, old.Broken }.Order(), morning.Links.Select(l => l.UserId));
            Assert.Equal(evening.Mutes.Where(m => m.UserId != old.Unlinked), morning.Mutes);
            Assert.Equal([(old.Linked, "AAAAAAAAAA1"), (old.Linked, "BBBBBBBBBB1")], morning.Seen);
            Assert.Equal(1, morning.Notifications);
            return 0;
        });
        Assert.Equal(states, await h.StatesAsync());
    }

    /// <summary>
    /// What the previous image does to its rows: the second user unlinks (which revokes the token and deletes the states),
    /// the one without a link makes one, the linked one mutes, watches and is notified; a feed job stays queued.
    /// </summary>
    private static async Task<Guid> UsePreviousImageAsync(ItemHost previous, OldYouTubeData old)
    {
        await using var db = await previous.ContextAsync();
        await db.YouTubeAccountLinks.Where(l => l.UserId == old.Second).ExecuteDeleteAsync(Ct);
        await db.YouTubeSeenVideos.Where(v => v.UserId == old.Second).ExecuteDeleteAsync(Ct);
        await db.FeedEntryStates.Where(s => s.UserId == old.Second).ExecuteDeleteAsync(Ct);
        var job = OldYouTubeData.QueuedJob();
        db.AddRange(
            OldYouTubeData.Link(previous, old.Unlinked, "1//fake-third-rt"), OldYouTubeData.Mute(old.Unlinked, ChannelA),
            OldYouTubeData.Seen(old.Unlinked, "AAAAAAAAAA1", ChannelA), OldYouTubeData.Notification(old.Unlinked, old.Library, "AAAAAAAAAA3"),
            OldYouTubeData.Mute(old.Linked, ChannelA), OldYouTubeData.State(old.Linked, "AAAAAAAAAA3", watched: true),
            OldYouTubeData.Notification(old.Linked, old.Library, "AAAAAAAAAA3"), job);
        await db.SaveChangesAsync(Ct);
        return job.Id;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_restored_backup_from_before_the_upgrade_is_copied_again(DatabaseKind kind)
    {
        var (h, old) = await CreateOldAsync(kind, postgres);
        using var _ = h;
        var archived = await h.RowsAsync();
        var archive = await BackupAsync(h.Db);
        await h.StartNewAsync();
        var copied = await h.StoreAsync();
        await h.StartNewAsync(async host =>
        {
            await OkAsync(SendAsync(host, old, HttpMethod.Put, $"/channels/{ChannelA}/bell", old.Linked, new { on = false }));
            await OkAsync(host.SendAsync(HttpMethod.Delete, "/youtube/account", userId: old.Second));
            return 0;
        });
        Assert.NotEqual(copied, await h.StoreAsync());

        await RestoreOkAsync(h.Db, archive);

        var restored = await h.RowsAsync();
        Assert.Equal((0, 0), (restored.Count("AddonState"), restored.Count("AddonData")));
        string[] youTube = ["FeedEntryState", "ServerSettings", "UserNotification", "YouTubeAccountLink", "YouTubeChannelMute", "YouTubeSeenVideo"];
        Assert.DoesNotContain(restored.ChangesSince(archived), c => youTube.Contains(c.Split(' ')[0]));

        await h.StartNewAsync();

        Assert.Equal(copied, await h.StoreAsync());
        var state = await h.StateAsync();
        Assert.Equal((AddonStatus.Loaded, 1, false), (state.Status, state.StoreSchemaVersion, state.RestorePending));
        Assert.Equal(["UserNotification -2 +2"], (await h.RowsAsync()).ChangesSince(restored).Where(c => youTube.Contains(c.Split(' ')[0])));
        Assert.Equal(Bells(true, false), await h.StartNewAsync(host => BellsAsync(host, old, old.Linked)));
    }
}
