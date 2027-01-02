using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Import;
using Snugshelf.Import.Sync;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Import.Plex;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Api;
using Snugshelf.Tests.Shared.Plex;
using static Snugshelf.IntegrationTests.Addons.PlexUpgrade.PlexUpgradeHost;
using static Snugshelf.IntegrationTests.Backup.BackupTestSupport;

namespace Snugshelf.IntegrationTests.Addons.PlexUpgrade;

/// <summary>
/// The matrix "Old and new" of the work package <c>2026-12-30-m8-plex-addon</c> with the real package of
/// <c>snugshelf.plex</c> on a database of the image with the built-in Plex code (<see cref="OldPlexData"/>): upgrade,
/// rollback, upgrade again, "Delete data" and restore. Both providers.
/// </summary>
/// <remarks>
/// The previous image is this server without the package: what it would write the tests write in its place. That the real
/// built-in code reads the rows is a manual check with the real image.
/// </remarks>
public sealed class PlexUpgradeTests(PostgresFixture postgres)
{
    private const string Missing = "Missing 1 The image no longer ships this addon.";

    /// <summary><c>AddonFixtures.StartAsync</c> adds the acting admin of each start.</summary>
    private const string AdminOfTheStart = "User -0 +1";

    private const string OtherIdentifier = "snugshelf-fedcba9876543210fedcba9876543210";

    /// <summary>What every request without a signed-in user sends, on the previous image too.</summary>
    private const string ServerRequests = "server snugshelf-import";

    private static readonly string[] ImportTables =
    [
        "ImportAccountMap", "ImportRecord", "ImportRun", "ImportSource", "ImportSourceItem", "ImportSourceItemKey", "ImportSourceLibrary", "PlayEvent", "Playlist",
        "PlaylistEntry", "ServerSettings", "UserItemState", "WatchlistWish",
    ];

    private static bool IsImportTable(string change) => ImportTables.Contains(change.Split(' ')[0]);

    private static async Task<(string? Error, string State)> SelfImportAsync(ItemHost host, Guid job)
    {
        var view = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"/self-import/jobs/{job}", null, OldPlexData.Owner));
        return ((string?)view["errorCode"], (string)view["state"]!);
    }

    private static async Task<string> SignInAsync(ItemHost host) => await PlexSelfImportTests.SignInAsync(host, OldPlexData.Owner);

    private static Task<List<PlayEvent>> EventsAsync(PlexUpgradeHost h, string ratingKey) => h.ReadAsync(db => db.PlayEvents.AsNoTracking()
        .Where(e => e.ImportSourceId == OldPlexData.Source && e.ItemId == OldPlexData.ItemOf(ratingKey)).ToListAsync(Ct));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_upgrade_loads_the_addon_copies_the_identifier_and_changes_no_other_row(DatabaseKind kind)
    {
        using var h = await CreateOldAsync(kind, postgres);
        var before = await h.RowsAsync();

        var sources = await h.StartNewAsync(async host =>
            await host.ReadAsync<List<ImportSourceView>>(await host.SendAsync(HttpMethod.Get, "/import/sources")), importRuns: false);

        // The two queued jobs end without doing anything here, the next test runs them.
        Assert.Equal(["AddonData -0 +1", "AddonState -0 +1", "Job -2 +2", "SecurityAudit -0 +1", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(before));
        Assert.Equal("Loaded 1", await h.AddonAsync());
        Assert.Equal([StoredIdentifier(OldPlexData.ClientIdentifier)], await h.StoreAsync());
        Assert.Empty(h.Plex.Server.Requests);
        var active = sources.Single(s => s.Id == OldPlexData.Source);
        Assert.Equal(("plex", true, "http://plex.test:32400/", true, OldPlexData.Schedule, true),
            (active.Type, active.TypeAvailable, active.Url, active.HasToken, active.Schedule, active.ParallelMode));
        Assert.Equal([("1", OldPlexData.Movies), ("2", OldPlexData.Shows)], active.Libraries.Select(l => (l.SourceLibraryKey, l.LibraryId)).Order());
        var archived = sources.Single(s => s.Id == OldPlexData.Archived);
        Assert.Equal(("plex", OldPlexData.SeededAt.AddDays(-31)), (archived.Type, archived.ArchivedAt));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task After_the_upgrade_the_queued_run_finishes_and_a_scheduled_one_writes_no_event_twice(DatabaseKind kind)
    {
        using var h = await CreateOldAsync(kind, postgres);
        h.PlayAgain("885", 30001, 1_766_000_000);
        var before = await h.RowsAsync();

        var (run, queuedSelf, oldCodes) = await h.StartNewAsync(async host =>
        {
            var runs = await host.ReadAsync<List<ImportRunView>>(await host.SendAsync(HttpMethod.Get, $"/import/runs?importSourceId={OldPlexData.Source}"));
            var old = await host.ReadAsync<ImportRunView>(await host.SendAsync(HttpMethod.Get, $"/import/runs/{OldPlexData.ImportedRun}"));
            return (await host.ReadAsync<ImportRunView>(await host.SendAsync(HttpMethod.Get, $"/import/runs/{runs.Single(r => r.JobId == OldPlexData.QueuedRun).Id}")),
                await SelfImportAsync(host, OldPlexData.QueuedSelfImport),
                new[] { old.Report!.Watchlist!.Error, (await SelfImportAsync(host, OldPlexData.ExpiredSelfImport)).Error, (await SelfImportAsync(host, OldPlexData.LimitedSelfImport)).Error });
        });

        Assert.Equal(ImportRunStatus.Succeeded, run.Status);
        Assert.Equal([("1", 0L, 5L, 6L, 1L, 0L), ("1001", 0L, 2L, 6L, 0L, 0L)],
            run.Report!.Users.Select(u => (u.SourceAccountKey, u.Imported, u.Unchanged, u.Unmatched, u.Plays, u.ParkedPlays)));
        Assert.Equal((0L, 1L, (string?)null), (run.Report.Watchlist!.Wishes, run.Report.Watchlist.Unchanged, run.Report.Watchlist.Error));
        Assert.Equal((PlexSeams.SignInExpired, "failed"), queuedSelf);
        Assert.Equal(["plex.rate_limited", "plex.token_expired", "plex.rate_limited"], oldCodes);
        var imported = await h.RowsAsync();
        // The new play adds an event and moves the record, the state and the source of its film; the two jobs are the queued ones.
        Assert.Equal(["AddonData -0 +1", "AddonState -0 +1", "ImportRecord -1 +1", "ImportRun -0 +1", "ImportSource -1 +1", "Job -2 +2", "PlayEvent -0 +1",
            "SecurityAudit -0 +1", AdminOfTheStart, "UserItemState -1 +1"], imported.ChangesSince(before));
        Assert.Equal(["21905:1732013899", "30001:1766000000"], (await EventsAsync(h, "885")).Select(e => e.SourceKey).Order(StringComparer.Ordinal));
        var film = OldPlexData.ItemOf("885");
        Assert.Equal(1, await h.ReadAsync(db => (from r in db.ImportRecords
                                                 join i in db.ImportSourceItems on r.ImportSourceItemId equals i.Id
                                                 where i.ImportSourceId == OldPlexData.Source && i.ItemId == film
                                                 select r.ImportedPlayOffset).SingleAsync(Ct)));
        var state = await h.ReadAsync(db => db.UserItemStates.AsNoTracking().SingleAsync(s => s.UserId == OldPlexData.Owner && s.ItemId == film, Ct));
        Assert.Equal((3, DateTimeOffset.FromUnixTimeSeconds(1_766_000_000)), (state.PlayCount, state.LastPlayedAt));
        Assert.Equal([ServerRequests], h.TakeIdentifiers());

        await h.StartNewAsync(async host =>
        {
            var due = new DateTimeOffset(2026, 12, 30, 4, 30, 0, TimeSpan.Zero);
            Assert.Equal([OldPlexData.Source],
                await host.Host.Services.GetRequiredService<ImportScheduleService>().EnqueueDueAsync(TimeZoneInfo.Utc, due.AddMinutes(-1), due, Ct));
            await host.WaitForIdleAsync(Core.Jobs.JobKinds.ImportRun);
            return 0;
        });

        Assert.Equal(["ImportRun -0 +1", "ImportSource -1 +1", "Job -0 +1", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(imported));
        Assert.Equal([ImportRunStatus.Succeeded, ImportRunStatus.Succeeded, ImportRunStatus.Succeeded],
            await h.ReadAsync(db => db.ImportRuns.AsNoTracking().Select(r => r.Status).ToListAsync(Ct)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task After_the_upgrade_a_self_import_sends_the_old_identifier_and_updates_the_playlist_of_the_previous_image(DatabaseKind kind)
    {
        using var h = await CreateOldAsync(kind, postgres);
        await h.StartNewAsync(importRuns: false);
        var before = await h.RowsAsync();
        h.PlaylistEntries.RemoveAt(0);

        await h.StartNewAsync(async host =>
            await PlexSelfImportTests.RunAsync(host, OldPlexData.Owner, await SignInAsync(host), ["playlists", "watched", "ratings"], PlexScenario.MachineIdentifier));

        Assert.Equal([ServerRequests, "user " + OldPlexData.ClientIdentifier], h.TakeIdentifiers());
        Assert.Equal(["Job -0 +1", "Playlist -1 +1", "PlaylistEntry -2 +1", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(before));
        var playlist = await h.ReadAsync(db => db.Playlists.AsNoTracking().SingleAsync(Ct));
        Assert.Equal((OldPlexData.Playlist, OldPlexData.PlaylistKey), (playlist.Id, playlist.ImportKey));
        Assert.Equal([OldPlexData.ItemOf("304")], await h.ReadAsync(db => db.PlaylistEntries.AsNoTracking().Select(e => e.ItemId).ToListAsync(Ct)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_new_image_after_the_previous_one_keeps_the_identifier_of_its_store_also_when_the_column_differs(DatabaseKind kind)
    {
        using var h = await CreateOldAsync(kind, postgres);
        await h.StartNewAsync(importRuns: false);
        await h.StartWithoutPackageAsync();
        await h.SetColumnAsync(OtherIdentifier);
        var before = await h.RowsAsync();

        await h.StartNewAsync(SignInAsync);

        Assert.Equal(["AddonState -1 +1", "SecurityAudit -0 +1", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(before));
        Assert.Equal("Loaded 1", await h.AddonAsync());
        Assert.Equal([StoredIdentifier(OldPlexData.ClientIdentifier)], await h.StoreAsync());
        Assert.Equal(OtherIdentifier, await h.ColumnAsync());
        Assert.Equal(["user " + OldPlexData.ClientIdentifier], h.TakeIdentifiers());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_identifier_first_created_on_the_new_image_stays_in_its_store_and_the_column_stays_empty_for_the_previous_one(DatabaseKind kind)
    {
        using var h = await CreateOldAsync(kind, postgres);
        await h.SetColumnAsync(null);
        await h.StartNewAsync(importRuns: false);
        Assert.Empty(await h.StoreAsync());
        await h.StartNewAsync(SignInAsync);
        var sent = Assert.Single(h.TakeIdentifiers());
        Assert.Matches("^user snugshelf-[0-9a-f]{32}$", sent);
        var created = sent["user ".Length..];
        await h.StartWithoutPackageAsync();
        Assert.Null(await h.ColumnAsync());
        await h.SetColumnAsync(OtherIdentifier);

        await h.StartNewAsync(SignInAsync);

        Assert.Equal([StoredIdentifier(created)], await h.StoreAsync());
        Assert.Equal(["user " + created], h.TakeIdentifiers());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_the_package_the_row_is_missing_every_import_row_stays_and_delete_data_is_refused_while_a_source_is_active(DatabaseKind kind)
    {
        using var h = await CreateOldAsync(kind, postgres);
        await h.StartNewAsync();
        var before = await h.RowsAsync();

        await h.StartWithoutPackageAsync();

        var missing = await h.RowsAsync();
        Assert.Equal(["AddonState -1 +1", AdminOfTheStart], missing.ChangesSince(before));
        Assert.Equal(Missing, await h.AddonAsync());

        var refusal = await h.StartWithoutPackageAsync(async host =>
        {
            using var response = await DeleteDataAsync(host);
            return (response.StatusCode, await ItemHost.CodeAsync(response));
        });

        Assert.Equal((HttpStatusCode.Conflict, "addon.data_in_use"), refusal);
        Assert.Equal([AdminOfTheStart], (await h.RowsAsync()).ChangesSince(missing));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task With_every_source_archived_delete_data_removes_the_addon_and_its_store_and_the_history_stays(DatabaseKind kind)
    {
        using var h = await CreateOldAsync(kind, postgres);
        await h.StartNewAsync();
        await h.StartWithoutPackageAsync(async host =>
        {
            using var response = await host.SendAsync(HttpMethod.Delete, $"/import/sources/{OldPlexData.Source}");
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            return 0;
        });
        var before = await h.RowsAsync();

        await h.StartWithoutPackageAsync(async host =>
        {
            var accepted = await host.ReadAsync<JobAccepted>(await DeleteDataAsync(host), HttpStatusCode.Accepted);
            return await host.WaitForJobAsync(accepted.JobId);
        });

        var after = await h.RowsAsync();
        Assert.Equal(["AddonData -1 +0", "AddonState -1 +0", "Job -0 +1", "SecurityAudit -0 +1", AdminOfTheStart], after.ChangesSince(before));
        Assert.Equal((2, 20, 20, 25), (after.Count("ImportSource"), after.Count("ImportSourceItem"), after.Count("ImportRecord"), after.Count("PlayEvent")));
        Assert.Equal("no row", await h.AddonAsync());
        Assert.Empty(await h.StoreAsync());
        Assert.False(Directory.Exists(Path.Combine(AddonFixtures.AddonsRoot(h.Db), AddonFixtures.PlexId)));

        await h.StartNewAsync();

        Assert.Equal([StoredIdentifier(OldPlexData.ClientIdentifier)], await h.StoreAsync());
        Assert.Equal(["AddonData -0 +1", "AddonState -0 +1", "SecurityAudit -0 +1", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(after));
    }

    /// <summary>
    /// "Delete data" on the previous image, which does not count its built-in sources: the job is not run here, its result
    /// (addon row, store and folder gone, every source still active) is written by hand.
    /// </summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_an_addon_row_the_next_start_copies_the_identifier_again(DatabaseKind kind)
    {
        using var h = await CreateOldAsync(kind, postgres);
        await h.StartNewAsync();
        await h.StartWithoutPackageAsync();
        await h.ReadAsync(async db =>
        {
            Assert.Equal(1, await db.AddonData.Where(d => d.AddonId == AddonFixtures.PlexId).ExecuteDeleteAsync(Ct));
            return await db.AddonStates.Where(a => a.AddonId == AddonFixtures.PlexId).ExecuteDeleteAsync(Ct);
        });
        Directory.Delete(Path.Combine(AddonFixtures.AddonsRoot(h.Db), AddonFixtures.PlexId), recursive: true);
        var before = await h.RowsAsync();
        h.TakeIdentifiers();

        await h.StartNewAsync(SignInAsync);

        Assert.Equal(["AddonData -0 +1", "AddonState -0 +1", "SecurityAudit -0 +1", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(before));
        Assert.Equal("Loaded 1", await h.AddonAsync());
        Assert.Equal([StoredIdentifier(OldPlexData.ClientIdentifier)], await h.StoreAsync());
        Assert.Equal(["user " + OldPlexData.ClientIdentifier], h.TakeIdentifiers());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_restored_backup_of_the_previous_image_is_copied_again_with_its_sources_records_and_playlists(DatabaseKind kind)
    {
        using var h = await CreateOldAsync(kind, postgres);
        var archived = await h.RowsAsync();
        var archive = await BackupAsync(h.Db);
        h.PlayAgain("885", 30001, 1_766_000_000);
        h.PlaylistEntries.RemoveAt(0);
        await h.StartNewAsync(async host =>
        {
            await PlexSelfImportTests.RunAsync(host, OldPlexData.Owner, await SignInAsync(host), ["playlists"], PlexScenario.MachineIdentifier);
            using var response = await host.SendAsync(HttpMethod.Delete, $"/import/sources/{OldPlexData.Source}");
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            return 0;
        });
        Assert.Equal(["ImportRecord -1 +1", "ImportRun -0 +1", "ImportSource -1 +1", "PlayEvent -0 +1", "Playlist -1 +1", "PlaylistEntry -2 +1", "UserItemState -1 +1"],
            (await h.RowsAsync()).ChangesSince(archived).Where(IsImportTable));

        await RestoreOkAsync(h.Db, archive);

        var restored = await h.RowsAsync();
        Assert.Empty(restored.ChangesSince(archived));
        Assert.Equal((0, 0), (restored.Count("AddonData"), restored.TablesWith(AddonFixtures.PlexId).Count));

        await h.StartNewAsync(importRuns: false);

        // The restore ends sessions, interrupts the two queued jobs and makes the start repair the five other addons.
        Assert.Equal(["AddonData -0 +1", "AddonState -5 +6", "AdminNotice -0 +1", "Job -2 +2", "SecurityAudit -0 +7", "User -4 +5"],
            (await h.RowsAsync()).ChangesSince(restored));
        Assert.Equal([(JobState.Interrupted, "db.restored"), (JobState.Interrupted, "db.restored")], await h.ReadAsync(async db =>
            (await db.Jobs.AsNoTracking().Where(j => j.Id == OldPlexData.QueuedRun || j.Id == OldPlexData.QueuedSelfImport).ToListAsync(Ct))
                .Select(j => (j.State, j.Error))));
        Assert.Equal("Loaded 1", await h.AddonAsync());
        Assert.Equal([StoredIdentifier(OldPlexData.ClientIdentifier)], await h.StoreAsync());
        h.TakeIdentifiers();
        await h.StartNewAsync(SignInAsync);
        Assert.Equal(["user " + OldPlexData.ClientIdentifier], h.TakeIdentifiers());
    }
}
