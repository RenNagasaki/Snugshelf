using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.Data.YouTube;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.YouTube.YouTubeHosts;

namespace Snugshelf.IntegrationTests.YouTube;

/// <summary>
/// Pairs of writers of one user's YouTube rows on real databases, interleaved by a <see cref="WriteGate"/> in the host. The
/// usual pattern: the first writer stops after its write and before its commit, the second one runs until the database
/// makes it wait, so it has read the old state; then the first one commits. No test may end with a failed command, which
/// covers deadlocks and serialization errors.
/// </summary>
public sealed class YouTubeConcurrencyTests(PostgresFixture postgres)
{
    private const string OtherClient = "client-2.apps.example";

    private const string Renamed = "Umbenannt";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<DatabaseKind, bool> KindsAndOrders => new()
    {
        { DatabaseKind.Postgres, true }, { DatabaseKind.Postgres, false }, { DatabaseKind.Sqlite, true }, { DatabaseKind.Sqlite, false },
    };

    private static FakeYouTube Fake() => new()
    {
        Subscriptions = [Subscribed(ChannelA), Subscribed(ChannelB), Subscribed(ChannelC)],
    };

    private static FakeYouTube.Subscription Subscribed(string channel) => new(channel, channel, Start.AddYears(-1));

    private Task<YouTubeScene> SceneAsync(DatabaseKind kind, WriteGate gate, FakeYouTube? fake = null) =>
        LinkedSceneAsync(kind, postgres, fake ?? Fake(), services: gate.Use);

    /// <summary>A write of the addon's store whose value contains <paramref name="part"/>.</summary>
    private static Func<DbCommand, bool> Writes(string part) => c =>
        c.CommandText.Contains("\"AddonData\"", StringComparison.Ordinal) && !c.CommandText.StartsWith("SELECT", StringComparison.Ordinal)
        && Texts(c).Any(v => v.Contains(part, StringComparison.Ordinal));

    private static Func<DbCommand, bool> Deletes(string table) => c => c.CommandText.Contains($"DELETE FROM \"{table}\"", StringComparison.Ordinal);

    private static Func<DbCommand, bool> DeletesRow(string row) => c => Deletes("AddonData")(c) && Texts(c).Contains(row);

    private static Func<DbCommand, bool> Reads(string row) => c =>
        c.CommandText.Contains("FROM \"AddonData\"", StringComparison.Ordinal) && !c.CommandText.Contains("DELETE", StringComparison.Ordinal) && Texts(c).Contains(row);

    private static IEnumerable<string> Texts(DbCommand command) => command.Parameters.Cast<DbParameter>().Select(p => p.Value).OfType<string>();

    /// <summary><paramref name="first"/> stands before its commit while the second writer runs into it.</summary>
    private static async Task CommitWhileOtherWaitsAsync(WriteGate gate, YouTubeScene scene, WriteGate.Hold first)
    {
        await gate.WaitForBlockedAsync(scene.Host);
        first.Release();
    }

    private static async Task<Guid> StartHousekeepingAsync(YouTubeScene scene) =>
        (await scene.Host.Host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync(new JobRequest(JobKinds.Housekeeping), Ct)).JobId;

    private static Task<HttpResponseMessage> UnlinkAsync(YouTubeScene scene, Guid? user = null) =>
        scene.Host.SendAsync(HttpMethod.Delete, "/youtube/account", userId: user ?? scene.User);

    private static Task<HttpResponseMessage> DeleteUserAsync(YouTubeScene scene) =>
        scene.Host.SendAsync(HttpMethod.Delete, $"/users/{scene.User}?purgeHistory=false");

    private static Task<HttpResponseMessage> CallbackAsync(ItemHost host, string consentUrl) =>
        host.Client.GetAsync($"/api/v1/youtube/oauth/callback?state={Uri.EscapeDataString(Query(consentUrl)["state"])}&code=auth-code-2", Ct);

    private static async Task LinkedAsync(Task<HttpResponseMessage> callback)
    {
        using var response = await callback;
        Assert.Equal((HttpStatusCode.Redirect, "/account/youtube"), (response.StatusCode, response.Headers.Location?.ToString()));
    }

    private static async Task<int> UserRowsAsync(YouTubeScene scene)
    {
        await using var db = await scene.Host.ContextAsync();
        return await db.AddonData.CountAsync(d => d.AddonId == YouTubeStoreLayout.AddonId && d.UserId == scene.User, Ct);
    }

    [Theory]
    [MemberData(nameof(KindsAndOrders))]
    public async Task A_title_refresh_and_needs_relink_both_keep_their_effect(DatabaseKind kind, bool titleFirst)
    {
        var gate = new WriteGate();
        await using var scene = await SceneAsync(kind, gate);
        scene.Fake.OwnChannel = ("UCownownownownownownownw", Renamed);
        Guid job;
        Task change;
        if (titleFirst)
        {
            var title = gate.HoldCommitOf(Writes(Renamed));
            job = await YouTubeBackend.StartFeedsAsync(scene.Host);
            await title.Reached;
            change = ConfigureClientAsync(scene.Host, OtherClient);
            await CommitWhileOtherWaitsAsync(gate, scene, title);
        }
        else
        {
            var refresh = gate.HoldBeginAfter(Reads(YouTubeStoreLayout.LinkKey));
            job = await YouTubeBackend.StartFeedsAsync(scene.Host);
            await refresh.Reached;
            var mark = gate.HoldCommitOf(Writes(LinkStates.NeedsRelink));
            change = ConfigureClientAsync(scene.Host, OtherClient);
            await mark.Reached;
            refresh.Release();
            await CommitWhileOtherWaitsAsync(gate, scene, mark);
        }
        await change;
        await scene.Host.WaitForJobAsync(job);

        var link = (await YouTubeBackend.StoredLinkAsync(scene.Host, scene.User))!;
        Assert.Equal((LinkStates.NeedsRelink, YouTubeCodes.ClientChanged, titleFirst ? Renamed : "Mein Kanal"), (link.State, link.Reason, link.Title));
        gate.AssertNothingFailed();
    }

    [Theory]
    [MemberData(nameof(KindsAndOrders))]
    public async Task A_link_made_with_the_former_client_never_stays_active(DatabaseKind kind, bool callbackFirst)
    {
        var gate = new WriteGate();
        await using var scene = await SceneAsync(kind, gate);
        var url = await StartLinkAsync(scene.Host, scene.User);
        Task change;
        Task<HttpResponseMessage> callback;
        if (callbackFirst)
        {
            var link = gate.HoldCommitOf(Writes("clientIdAtLink"));
            callback = CallbackAsync(scene.Host, url);
            await link.Reached;
            change = ConfigureClientAsync(scene.Host, OtherClient);
            await CommitWhileOtherWaitsAsync(gate, scene, link);
        }
        else
        {
            var client = gate.HoldCommitOf(Writes(OtherClient));
            change = ConfigureClientAsync(scene.Host, OtherClient);
            await client.Reached;
            callback = CallbackAsync(scene.Host, url);
            await CommitWhileOtherWaitsAsync(gate, scene, client);
        }
        await change;
        await LinkedAsync(callback);

        var stored = (await YouTubeBackend.StoredLinkAsync(scene.Host, scene.User))!;
        Assert.Equal((LinkStates.NeedsRelink, YouTubeCodes.ClientChanged, FakeYouTube.ClientId, Start), (stored.State, stored.Reason, stored.ClientId, stored.FeedBaselineAt));
        gate.AssertNothingFailed();
    }

    [Theory]
    [MemberData(nameof(KindsAndOrders))]
    public async Task Marking_the_links_of_the_former_client_spares_one_just_made_with_the_new_client(DatabaseKind kind, bool markFirst)
    {
        var gate = new WriteGate();
        await using var scene = await SceneAsync(kind, gate);
        Task change;
        Task<HttpResponseMessage> callback;
        if (markFirst)
        {
            var mark = gate.HoldCommitOf(Writes(LinkStates.NeedsRelink));
            change = ConfigureClientAsync(scene.Host, OtherClient);
            await mark.Reached;
            callback = CallbackAsync(scene.Host, await StartLinkAsync(scene.Host, scene.User));
            await CommitWhileOtherWaitsAsync(gate, scene, mark);
        }
        else
        {
            // The new client is committed, the links to mark are not read yet.
            var list = gate.HoldBefore(c => Reads(YouTubeStoreLayout.LinkKey)(c) && c.CommandText.Contains("ORDER BY", StringComparison.Ordinal));
            change = ConfigureClientAsync(scene.Host, OtherClient);
            await list.Reached;
            var link = gate.HoldCommitOf(Writes("clientIdAtLink"));
            callback = CallbackAsync(scene.Host, await StartLinkAsync(scene.Host, scene.User));
            await link.Reached;
            list.Release();
            await CommitWhileOtherWaitsAsync(gate, scene, link);
        }
        await change;
        await LinkedAsync(callback);

        var stored = (await YouTubeBackend.StoredLinkAsync(scene.Host, scene.User))!;
        Assert.Equal((LinkStates.Active, null, OtherClient, Start), (stored.State, stored.Reason, stored.ClientId, stored.FeedBaselineAt));
        gate.AssertNothingFailed();
    }

    [Theory]
    [MemberData(nameof(KindsAndOrders))]
    public async Task Two_bell_toggles_at_the_same_time_both_count(DatabaseKind kind, bool firstRemovesTheRow)
    {
        var gate = new WriteGate();
        await using var scene = await SceneAsync(kind, gate);
        if (firstRemovesTheRow)
            await scene.BellAsync(ChannelA, on: false);

        var first = gate.HoldCommitOf(firstRemovesTheRow ? DeletesRow(YouTubeStoreLayout.MutesKey) : Writes(ChannelA));
        var a = scene.BellAsync(ChannelA, on: firstRemovesTheRow);
        await first.Reached;
        var b = scene.BellAsync(ChannelB, on: false);
        await CommitWhileOtherWaitsAsync(gate, scene, first);
        await Task.WhenAll(a, b);

        StoredMute[] both = [new(scene.User, ChannelA), new(scene.User, ChannelB)];
        Assert.Equal(firstRemovesTheRow ? both[1..] : both, await YouTubeBackend.MutesAsync(scene.Host));
        gate.AssertNothingFailed();
    }

    [Theory]
    [MemberData(nameof(KindsAndOrders))]
    public async Task A_bell_toggle_and_the_pruning_of_the_feed_job_both_count(DatabaseKind kind, bool pruningFirst)
    {
        var gate = new WriteGate();
        await using var scene = await SceneAsync(kind, gate);
        await scene.BellAsync(ChannelB, on: false);
        await scene.BellAsync(ChannelC, on: false);
        // Takes the title refresh, so the next run writes nothing before it prunes.
        await YouTubeBackend.RunFeedsAsync(scene.Host);
        scene.Fake.Subscriptions = [Subscribed(ChannelA), Subscribed(ChannelB)];
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromHours(7));
        Guid job;
        Task toggle;
        if (pruningFirst)
        {
            var pruning = gate.HoldCommitOf(Writes(ChannelB));
            job = await YouTubeBackend.StartFeedsAsync(scene.Host);
            await pruning.Reached;
            toggle = scene.BellAsync(ChannelA, on: false);
            await CommitWhileOtherWaitsAsync(gate, scene, pruning);
        }
        else
        {
            var pruning = gate.HoldBeginAfter(Reads(YouTubeStoreLayout.MutesKey));
            job = await YouTubeBackend.StartFeedsAsync(scene.Host);
            await pruning.Reached;
            var toggled = gate.HoldCommitOf(Writes(ChannelA));
            toggle = scene.BellAsync(ChannelA, on: false);
            await toggled.Reached;
            pruning.Release();
            await CommitWhileOtherWaitsAsync(gate, scene, toggled);
        }
        await toggle;
        await scene.Host.WaitForJobAsync(job);

        Assert.Equal([new StoredMute(scene.User, ChannelA), new StoredMute(scene.User, ChannelB)], await YouTubeBackend.MutesAsync(scene.Host));
        gate.AssertNothingFailed();
    }

    public enum LateWriter
    {
        Bell,
        State,
        NeedsRelink,
    }

    /// <summary>With <c>false</c> before its transaction, with <c>true</c> in it, after it read the link and before the version check (only Postgres lets others write then).</summary>
    public static TheoryData<DatabaseKind, LateWriter, bool> LateWriters
    {
        get
        {
            var data = new TheoryData<DatabaseKind, LateWriter, bool>();
            foreach (var writer in Enum.GetValues<LateWriter>())
            {
                data.Add(DatabaseKind.Postgres, writer, false);
                data.Add(DatabaseKind.Postgres, writer, true);
                data.Add(DatabaseKind.Sqlite, writer, false);
            }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(LateWriters))]
    public async Task A_write_that_began_before_an_unlink_and_a_new_link_leaves_the_new_link_alone(DatabaseKind kind, LateWriter writer, bool insideTheTransaction)
    {
        var gate = new WriteGate();
        await using var scene = await SceneAsync(kind, gate);
        var before = await LinkRowAsync(scene);
        if (writer == LateWriter.NeedsRelink)
            scene.Fake.RefreshError = "invalid_grant";
        var late = insideTheTransaction
            ? gate.HoldBefore(c => Reads(YouTubeStoreLayout.LinkKey)(c) && c.CommandText.Contains("length(", StringComparison.OrdinalIgnoreCase))
            : gate.HoldBeginAfter(_ => true);
        var write = writer switch
        {
            LateWriter.Bell => scene.SendAsync(HttpMethod.Put, $"/channels/{ChannelA}/bell", new { on = false }),
            LateWriter.State => scene.SendAsync(HttpMethod.Put, $"/videos/{Video(1)}/state", new { watched = true }),
            _ => scene.SendAsync(HttpMethod.Get, "/channels"),
        };
        await late.Reached;
        scene.Fake.RefreshError = null;

        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.NoContent, (await UnlinkAsync(scene)).StatusCode);
        Assert.Equal("/account/youtube", await LinkAsync(scene.Host, scene.User));
        var relinked = await LinkRowAsync(scene);
        // The version alone does not tell the two rows apart.
        Assert.Equal(before.Version, relinked.Version);
        Assert.NotEqual(before.Value, relinked.Value);
        late.Release();

        using var answer = await write;
        if (writer == LateWriter.NeedsRelink)
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        else
            Assert.Equal((HttpStatusCode.Conflict, YouTubeCodes.NotLinked), (answer.StatusCode, await ItemHost.CodeAsync(answer)));
        Assert.Equal(relinked, await LinkRowAsync(scene));
        Assert.Empty(await YouTubeBackend.MutesAsync(scene.Host));
        Assert.Empty(await StatesAsync(scene.Host));
        gate.AssertNothingFailed();
    }

    private static async Task<(long Version, string Value)> LinkRowAsync(YouTubeScene scene)
    {
        await using var db = await scene.Host.ContextAsync();
        var row = await db.AddonData.AsNoTracking()
            .SingleAsync(d => d.AddonId == YouTubeStoreLayout.AddonId && d.UserId == scene.User && d.Key == YouTubeStoreLayout.LinkKey, Ct);
        return (row.Version, row.Value);
    }

    [Theory]
    [MemberData(nameof(KindsAndOrders))]
    public async Task A_watched_state_does_not_outlive_an_unlink(DatabaseKind kind, bool stateFirst)
    {
        var gate = new WriteGate();
        await using var scene = await SceneAsync(kind, gate);
        var first = gate.HoldCommitOf(stateFirst
            ? c => c.CommandText.Contains("INSERT INTO \"FeedEntryState\"", StringComparison.Ordinal)
            : DeletesRow(YouTubeStoreLayout.LinkKey));
        Task<HttpResponseMessage> State() => scene.SendAsync(HttpMethod.Put, $"/videos/{Video(1)}/state", new { watched = true });
        var held = stateFirst ? State() : UnlinkAsync(scene);
        await first.Reached;
        var waiting = stateFirst ? UnlinkAsync(scene) : State();
        await CommitWhileOtherWaitsAsync(gate, scene, first);

        using var state = await (stateFirst ? held : waiting);
        using var unlink = await (stateFirst ? waiting : held);
        Assert.Equal(HttpStatusCode.NoContent, unlink.StatusCode);
        Assert.Equal(stateFirst ? HttpStatusCode.OK : HttpStatusCode.Conflict, state.StatusCode);
        if (!stateFirst)
            Assert.Equal(YouTubeCodes.NotLinked, await ItemHost.CodeAsync(state));
        Assert.Empty(await StatesAsync(scene.Host));
        Assert.Equal(0, await UserRowsAsync(scene));
        gate.AssertNothingFailed();
    }

    [Theory]
    [MemberData(nameof(KindsAndOrders))]
    public async Task An_unlink_and_the_nightly_pruning_of_seen_videos_both_finish(DatabaseKind kind, bool unlinkFirst)
    {
        var gate = new WriteGate();
        await using var scene = await SceneAsync(kind, gate);
        scene.Fake.Feed(ChannelA, "Werkstatt", null, (Video(1), "Alt", Start.AddDays(-3)));
        await YouTubeBackend.RunFeedsAsync(scene.Host);
        scene.Fake.Feed(ChannelA, "Werkstatt", null, (Video(2), "Neu", Start.AddDays(-2)));
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromDays(20));
        await YouTubeBackend.RunFeedsAsync(scene.Host);
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromDays(11));

        await RunAgainstHousekeepingAsync(gate, scene, () => UnlinkAsync(scene), unlinkFirst, DeletesRow(YouTubeStoreLayout.LinkKey), Writes(Video(2)));

        Assert.Equal(0, await UserRowsAsync(scene));
        gate.AssertNothingFailed();
    }

    [Theory]
    [MemberData(nameof(KindsAndOrders))]
    public async Task An_unlink_and_the_nightly_deletion_of_old_states_both_finish(DatabaseKind kind, bool unlinkFirst)
    {
        var gate = new WriteGate();
        await using var scene = await SceneAsync(kind, gate);
        await SeedOldStatesAsync(scene, scene.User, 600);

        await RunAgainstHousekeepingAsync(gate, scene, () => UnlinkAsync(scene), unlinkFirst, Deletes("FeedEntryState"), Deletes("FeedEntryState"));

        Assert.Empty(await StatesAsync(scene.Host));
        Assert.Equal(0, await UserRowsAsync(scene));
        gate.AssertNothingFailed();
    }

    /// <summary>The night touches the old link twice: it clears an old title, and it deletes the link of a user who unlinked.</summary>
    public static TheoryData<DatabaseKind, bool, bool> OldRowsCases
    {
        get
        {
            var data = new TheoryData<DatabaseKind, bool, bool>();
            foreach (var kind in new[] { DatabaseKind.Postgres, DatabaseKind.Sqlite })
            {
                foreach (var unlinkFirst in new[] { true, false })
                {
                    data.Add(kind, unlinkFirst, true);
                    data.Add(kind, unlinkFirst, false);
                }
            }
            return data;
        }
    }

    /// <summary>The rows of the previous image: the unlink clears them in its own transaction, the night by age and by link.</summary>
    [Theory]
    [MemberData(nameof(OldRowsCases))]
    public async Task An_unlink_and_the_nightly_step_for_the_old_rows_both_finish(DatabaseKind kind, bool unlinkFirst, bool withTitle)
    {
        var gate = new WriteGate();
        await using var scene = await SceneAsync(kind, gate);
        await YouTubeBackend.SeedOldRowsAsync(scene.Host, scene.User);
        if (withTitle)
        {
            await using var db = await scene.Host.ContextAsync();
            Assert.Equal(1, await db.YouTubeAccountLinks.ExecuteUpdateAsync(u => u.SetProperty(l => l.Title, "Mein Kanal"), Ct));
        }
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromDays(31));

        await RunAgainstHousekeepingAsync(gate, scene, () => UnlinkAsync(scene), unlinkFirst, Deletes("YouTubeAccountLink"), Deletes("YouTubeSeenVideo"));

        Assert.Equal((0, 0, 0), await OldRowsAsync(scene));
        Assert.Equal(0, await UserRowsAsync(scene));
        gate.AssertNothingFailed();
    }

    public enum NightlyStep
    {
        OldRows,
        States,
        Seen,
    }

    public static TheoryData<DatabaseKind, bool, NightlyStep> UserDeletionCases
    {
        get
        {
            var data = new TheoryData<DatabaseKind, bool, NightlyStep>();
            foreach (var kind in new[] { DatabaseKind.Postgres, DatabaseKind.Sqlite })
            {
                foreach (var deletionFirst in new[] { true, false })
                {
                    foreach (var step in Enum.GetValues<NightlyStep>())
                        data.Add(kind, deletionFirst, step);
                }
            }
            return data;
        }
    }

    /// <summary>The deletion of a user takes the same rows as an unlink, but through the core's own steps.</summary>
    [Theory]
    [MemberData(nameof(UserDeletionCases))]
    public async Task A_user_deletion_and_the_nightly_steps_both_finish(DatabaseKind kind, bool deletionFirst, NightlyStep step)
    {
        var gate = new WriteGate();
        await using var scene = await SceneAsync(kind, gate);
        scene.Fake.Feed(ChannelA, "Werkstatt", null, (Video(1), "Alt", Start.AddDays(-3)));
        await YouTubeBackend.RunFeedsAsync(scene.Host);
        await YouTubeBackend.SeedOldRowsAsync(scene.Host, scene.User);
        await SeedOldStatesAsync(scene, scene.User, 600);
        await using (var db = await scene.Host.ContextAsync())
        {
            Assert.Equal(1, await db.YouTubeAccountLinks.ExecuteUpdateAsync(u => u.SetProperty(l => l.Title, "Mein Kanal"), Ct));
            // Postgres stores the updated row behind the seen ids, so a delete of all rows of the user meets those first.
            Assert.Equal(1, await db.AddonData.Where(d => d.UserId == scene.User && d.Key == YouTubeStoreLayout.LinkKey)
                .ExecuteUpdateAsync(u => u.SetProperty(d => d.UpdatedAt, d => d.UpdatedAt), Ct));
        }
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromDays(31));
        var nightWrite = step switch
        {
            NightlyStep.OldRows => Deletes("YouTubeSeenVideo"),
            NightlyStep.States => Deletes("FeedEntryState"),
            _ => Writes("feedBaselineAt"),
        };

        await RunAgainstHousekeepingAsync(gate, scene, () => DeleteUserAsync(scene), deletionFirst, Deletes("FeedEntryState"), nightWrite);

        await using (var db = await scene.Host.ContextAsync())
        {
            Assert.False(await db.Users.AnyAsync(u => u.Id == scene.User, Ct));
        }
        Assert.Equal((0, 0, 0), await OldRowsAsync(scene));
        Assert.Empty(await StatesAsync(scene.Host));
        Assert.Equal(0, await UserRowsAsync(scene));
        gate.AssertNothingFailed();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_relink_and_the_deletion_of_its_user_both_finish(DatabaseKind kind)
    {
        var gate = new WriteGate();
        await using var scene = await SceneAsync(kind, gate);
        var url = await StartLinkAsync(scene.Host, scene.User);
        var token = gate.HoldAfter(c => Writes("\"")(c) && Texts(c).Contains("$secret:refresh-token"));
        var callback = CallbackAsync(scene.Host, url);
        await token.Reached;

        var deletion = DeleteUserAsync(scene);
        await CommitWhileOtherWaitsAsync(gate, scene, token);

        await LinkedAsync(callback);
        using var response = await deletion;
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0, await UserRowsAsync(scene));
        gate.AssertNothingFailed();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unlink_that_fails_keeps_the_link_and_the_old_rows(DatabaseKind kind)
    {
        var gate = new WriteGate();
        await using var scene = await SceneAsync(kind, gate);
        await YouTubeBackend.SeedOldRowsAsync(scene.Host, scene.User);
        gate.FailNext(Deletes("FeedEntryState"));

        using (var failed = await UnlinkAsync(scene))
        {
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        }
        Assert.NotNull(await YouTubeBackend.StoredLinkAsync(scene.Host, scene.User));
        Assert.Equal((1, 1, 1), await OldRowsAsync(scene));

        using (var unlinked = await UnlinkAsync(scene))
        {
            Assert.Equal(HttpStatusCode.NoContent, unlinked.StatusCode);
        }
        Assert.Equal((0, 0, 0), await OldRowsAsync(scene));
    }

    private static async Task<(int Links, int Mutes, int Seen)> OldRowsAsync(YouTubeScene scene)
    {
        await using var db = await scene.Host.ContextAsync();
        return (await db.YouTubeAccountLinks.CountAsync(Ct), await db.YouTubeChannelMutes.CountAsync(Ct), await db.YouTubeSeenVideos.CountAsync(Ct));
    }

    /// <summary>
    /// The first of both stops where its next statement could need a row the other one holds: the request before its commit,
    /// the housekeeping before the statement after <paramref name="nightWrite"/>.
    /// </summary>
    private static async Task RunAgainstHousekeepingAsync(WriteGate gate, YouTubeScene scene, Func<Task<HttpResponseMessage>> request, bool requestFirst,
        Func<DbCommand, bool> requestWrite, Func<DbCommand, bool> nightWrite)
    {
        Guid job;
        Task<HttpResponseMessage> answer;
        if (requestFirst)
        {
            // SQLite could not start the job any more once the request holds the database.
            var night = gate.HoldBeginAfter(c => c.CommandText.Contains("UPDATE \"Job\"", StringComparison.Ordinal));
            job = await StartHousekeepingAsync(scene);
            await night.Reached;
            var written = gate.HoldCommitOf(requestWrite);
            answer = request();
            await written.Reached;
            night.Release();
            await CommitWhileOtherWaitsAsync(gate, scene, written);
        }
        else
        {
            var night = gate.HoldAfter(nightWrite);
            job = await StartHousekeepingAsync(scene);
            await night.Reached;
            answer = request();
            await CommitWhileOtherWaitsAsync(gate, scene, night);
        }
        using var response = await answer;
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await scene.Host.WaitForJobAsync(job);
    }

    /// <summary>
    /// Only Postgres locks single rows. Both delete the same rows with one statement each: a second connection holds the second
    /// row, so the unlink stops with the first one locked, and the night locks others until it needs one of those two.
    /// </summary>
    [Fact]
    public async Task An_unlink_and_the_nightly_deletion_of_the_same_states_do_not_lock_them_in_opposite_order()
    {
        var gate = new WriteGate();
        await using var scene = await SceneAsync(DatabaseKind.Postgres, gate);
        await SeedOldStatesAsync(scene, scene.User, 400);
        await using var holder = await scene.Host.ContextAsync();
        await using var transaction = await holder.Database.BeginTransactionAsync(Ct);
        var second = Video(1);
        Assert.Equal(1, await holder.FeedEntryStates.Where(s => s.ExternalId == second).ExecuteUpdateAsync(u => u.SetProperty(s => s.UpdatedAt, s => s.UpdatedAt), Ct));

        var unlink = UnlinkAsync(scene);
        await gate.WaitForBlockedAsync(scene.Host);
        var night = scene.Host.WaitForJobAsync(await StartHousekeepingAsync(scene));
        await gate.WaitForBlockedAsync(scene.Host, writers: 2, orUntil: night);
        await transaction.RollbackAsync(Ct);

        using var response = await unlink;
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await night;
        Assert.Empty(await StatesAsync(scene.Host));
        gate.AssertNothingFailed();
    }

    private static async Task SeedOldStatesAsync(YouTubeScene scene, Guid user, int count)
    {
        var old = Start.AddDays(-181);
        await using var db = await scene.Host.ContextAsync();
        db.FeedEntryStates.AddRange(Enumerable.Range(0, count).Select(i =>
            new FeedEntryState { UserId = user, SourceKind = YouTubeBackend.SourceKind, ExternalId = Video(i), WatchedAt = old, UpdatedAt = old }));
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>
    /// Stops writers of the host at a command or transaction border. Every hold catches the first match after it was set and
    /// lets all later ones pass.
    /// </summary>
    private sealed class WriteGate : IDbCommandInterceptor, IDbTransactionInterceptor
    {
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

        private readonly Lock _sync = new();
        private readonly List<Hold> _holds = [];
        private readonly ConcurrentQueue<string> _failures = new();
        private int _waitingToBegin;
        private Func<DbCommand, bool>? _failNext;

        public enum Point
        {
            BeforeCommand,
            AfterCommand,
            Commit,
            Begin,
        }

        public sealed class Hold(Point point, Func<DbCommand, bool> match)
        {
            private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public Point Point => point;

            public Func<DbCommand, bool> Match => match;

            /// <summary>The matching command ran; the commit or begin it waits for is still to come.</summary>
            public bool IsArmed { get; set; }

            /// <summary>The transaction of the matching command, for <see cref="Point.Commit"/>.</summary>
            public Guid? Transaction { get; set; }

            public Task Reached => _reached.Task.WaitAsync(Limit, Ct);

            public void Release() => _released.TrySetResult();

            public Task PassAsync()
            {
                _reached.TrySetResult();
                return _released.Task.WaitAsync(Limit, Ct);
            }
        }

        public void AssertNothingFailed() => Assert.True(_failures.IsEmpty, string.Join("\n\n", _failures));

        public void Use(IServiceCollection services) =>
            services.AddSingleton<IDbContextFactory<SnugshelfDbContext>>(sp => new SnugshelfDbContextFactory(sp.GetRequiredService<IDatabaseProvider>(),
                sp.GetRequiredService<ILoggerFactory>(), b => b.AddInterceptors(this), sp.GetRequiredService<TimeProvider>()));

        public Hold HoldBefore(Func<DbCommand, bool> command) => Add(Point.BeforeCommand, command);

        public Hold HoldAfter(Func<DbCommand, bool> command) => Add(Point.AfterCommand, command);

        /// <summary>Before the commit of the transaction in which <paramref name="command"/> runs.</summary>
        public Hold HoldCommitOf(Func<DbCommand, bool> command) => Add(Point.Commit, command);

        /// <summary>Before the begin of the first transaction after <paramref name="command"/>.</summary>
        public Hold HoldBeginAfter(Func<DbCommand, bool> command) => Add(Point.Begin, command);

        /// <summary>The next matching command does not reach the database and throws.</summary>
        public void FailNext(Func<DbCommand, bool> command) => _failNext = command;

        /// <summary>
        /// Until the database makes a writer wait: a row lock on Postgres, on SQLite the begin of a transaction while another
        /// one is open. Ends early with <paramref name="orUntil"/>. Polls on an autocommit connection, a transaction would see one snapshot of the activity.
        /// </summary>
        public async Task WaitForBlockedAsync(ItemHost host, int writers = 1, Task? orUntil = null)
        {
            await using var connection = host.Db.ConnectionString is { } connectionString ? new NpgsqlConnection(connectionString) : null;
            if (connection is not null)
                await connection.OpenAsync(Ct);
            var deadline = DateTime.UtcNow + Limit;
            while (orUntil is not { IsCompleted: true } && await BlockedAsync(connection) < writers)
            {
                Assert.True(DateTime.UtcNow < deadline, "No writer waits for the one that is held.");
                await Task.Delay(10, Ct);
            }
        }

        private async Task<long> BlockedAsync(NpgsqlConnection? connection)
        {
            if (connection is null)
                return Volatile.Read(ref _waitingToBegin);
            await using var poll = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid() AND wait_event_type = 'Lock'", connection);
            return (long)(await poll.ExecuteScalarAsync(Ct))!;
        }

        private Hold Add(Point point, Func<DbCommand, bool> match)
        {
            var hold = new Hold(point, match);
            lock (_sync)
                _holds.Add(hold);
            return hold;
        }

        private async ValueTask BeforeAsync(DbCommand command, CommandEventData data)
        {
            Hold? stop = null;
            lock (_sync)
            {
                if (_failNext?.Invoke(command) == true)
                {
                    _failNext = null;
                    throw new InvalidOperationException("The command fails for this test.");
                }
                foreach (var hold in _holds.Where(h => !h.IsArmed && h.Match(command)).ToList())
                {
                    if (hold.Point == Point.BeforeCommand && stop is null)
                    {
                        _holds.Remove(hold);
                        stop = hold;
                    }
                    else if (hold.Point == Point.Begin)
                    {
                        hold.IsArmed = true;
                    }
                    else if (hold.Point == Point.Commit && data.Context?.Database.CurrentTransaction is { } transaction)
                    {
                        (hold.IsArmed, hold.Transaction) = (true, transaction.TransactionId);
                    }
                }
            }
            if (stop is not null)
                await stop.PassAsync();
        }

        private async ValueTask AfterAsync(DbCommand command) =>
            await (Take(h => h.Point == Point.AfterCommand && h.Match(command))?.PassAsync() ?? Task.CompletedTask);

        private Hold? Take(Func<Hold, bool> match)
        {
            lock (_sync)
            {
                var hold = _holds.Find(h => match(h));
                if (hold is not null)
                    _holds.Remove(hold);
                return hold;
            }
        }

        public async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await BeforeAsync(command, eventData);
            return result;
        }

        public async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await BeforeAsync(command, eventData);
            return result;
        }

        public async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            await AfterAsync(command);
            return result;
        }

        public Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            _failures.Enqueue($"{eventData.Exception.Message}: {command.CommandText}");
            return Task.CompletedTask;
        }

        public async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData,
            InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            await (Take(h => h is { Point: Point.Begin, IsArmed: true })?.PassAsync() ?? Task.CompletedTask);
            Interlocked.Increment(ref _waitingToBegin);
            return result;
        }

        public ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Decrement(ref _waitingToBegin);
            return ValueTask.FromResult(result);
        }

        public async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            await (Take(h => h.Point == Point.Commit && h.Transaction == eventData.TransactionId)?.PassAsync() ?? Task.CompletedTask);
            return result;
        }
    }
}
