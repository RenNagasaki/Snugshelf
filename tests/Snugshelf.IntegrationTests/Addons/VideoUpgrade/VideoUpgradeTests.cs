using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using static Snugshelf.IntegrationTests.Addons.VideoUpgrade.VideoUpgradeHost;
using static Snugshelf.IntegrationTests.Backup.BackupTestSupport;

namespace Snugshelf.IntegrationTests.Addons.VideoUpgrade;

/// <summary>
/// The old/new matrix of the work package <c>2026-12-27-m8-video-addon</c> with the real package of
/// <c>snugshelf.video</c> on a database of the image with the built-in video types (<see cref="OldVideoData"/>): upgrade,
/// second start, lower version, an image without the addon, "Delete data" and restore. Both providers.
/// </summary>
/// <remarks>
/// The image without the addon is this server with an empty bundle. It has no video types at all, while the real previous
/// image has them built in, so the effects of ADDONS.md 9.2 show here and not there.
/// </remarks>
public sealed class VideoUpgradeTests(PostgresFixture postgres)
{
    private const string AllTypes = "movies:snugshelf.video shows:snugshelf.video clips:snugshelf.video youtube:";
    private const string NotShipped = "The image no longer ships this addon.";
    private const string Unavailable = "cleanup.rule.library_type_unavailable";

    /// <summary><c>AddonFixtures.StartAsync</c> adds the acting admin of each start.</summary>
    private const string AdminOfTheStart = "User -0 +1";

    private static readonly string[] StoredLibraries =
    [
        "Clips clips " + OldVideoData.ClipSettings, "Movies movies " + OldVideoData.MovieSettings, "Shows shows " + OldVideoData.ShowSettings,
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (string, bool, string?)[] Armed => [("Old movies", false, null), ("Old shows", false, null)];

    private static (string, bool, string?)[] Disarmed => [("Old movies", true, Unavailable), ("Old shows", true, Unavailable)];

    private sealed record Seen(string Addon, string Types, IReadOnlyList<string> Libraries, HttpStatusCode Movie, HttpStatusCode Episode);

    private static async Task<Seen> SeeAsync(ItemHost host, OldVideoData old)
    {
        var (addon, types) = await LoadedAsync(host);
        return new Seen(addon, types, await VisibleLibrariesAsync(host, old.Reader), await StatusAsync(host, $"/items/{old.Movie}", old.Reader),
            await StatusAsync(host, $"/items/{old.Episode}", old.Reader));
    }

    private static void AssertEverythingVisible(string version, Seen seen)
    {
        Assert.Equal((version + " loaded", AllTypes), (seen.Addon, seen.Types));
        Assert.Equal(StoredLibraries, seen.Libraries);
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (seen.Movie, seen.Episode));
    }

    private static async Task AssertStoredFormatAsync(TestDatabase db)
    {
        await using var context = db.CreateContexts().CreateDbContext();
        Assert.Equal(["clips", "movies", "shows"], await context.Database.SqlQueryRaw<string>("""SELECT "Type" AS "Value" FROM "Library" ORDER BY "Name" """).ToListAsync(Ct));
        Assert.Equal(["clip", "show", "movie", "season", "episode"],
            await context.Database.SqlQueryRaw<string>("""SELECT "Kind" AS "Value" FROM "Item" ORDER BY "Title" """).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_upgrade_installs_and_loads_the_addon_and_changes_no_other_row(DatabaseKind kind)
    {
        var (h, old) = await CreateOldAsync(kind, postgres);
        using var _ = h;
        await AssertStoredFormatAsync(h.Db);
        var before = await h.RowsAsync();

        var seen = await h.StartAsync("1.0.0", host => SeeAsync(host, old));

        AssertEverythingVisible("1.0.0", seen);
        Assert.Equal(["AddonState -0 +1", "SecurityAudit -0 +1", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(before));
        Assert.Equal(["AddonInstalled new ->1.0.0"], await h.AuditsAsync());
        Assert.Equal(Armed, await h.RulesAsync());
        Assert.Empty(await h.OpenNoticesAsync());
        await AssertStoredFormatAsync(h.Db);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_second_start_with_the_same_version_writes_nothing(DatabaseKind kind)
    {
        var (h, old) = await CreateOldAsync(kind, postgres);
        using var _ = h;
        await h.StartAsync("1.0.0", host => SeeAsync(host, old));
        var before = await h.RowsAsync();

        var seen = await h.StartAsync("1.0.0", host => SeeAsync(host, old));

        AssertEverythingVisible("1.0.0", seen);
        Assert.Equal([AdminOfTheStart], (await h.RowsAsync()).ChangesSince(before));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_lower_version_and_the_higher_one_again_load_in_the_same_start_and_change_no_other_row(DatabaseKind kind)
    {
        var (h, old) = await CreateOldAsync(kind, postgres);
        using var _ = h;
        await h.StartAsync("1.1.0", host => SeeAsync(host, old));
        var before = await h.RowsAsync();

        var lower = await h.StartAsync("1.0.0", host => SeeAsync(host, old));

        AssertEverythingVisible("1.0.0", lower);
        var afterLower = await h.RowsAsync();
        Assert.Equal(["AddonState -1 +1", "SecurityAudit -0 +1", AdminOfTheStart], afterLower.ChangesSince(before));

        var higher = await h.StartAsync("1.1.0", host => SeeAsync(host, old));

        AssertEverythingVisible("1.1.0", higher);
        Assert.Equal(["AddonState -1 +1", "SecurityAudit -0 +1", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(afterLower));
        Assert.Equal(["AddonInstalled new ->1.1.0", "AddonUpdated pending 1.1.0->1.0.0", "AddonUpdated pending 1.0.0->1.1.0"], await h.AuditsAsync());
        var row = await h.StateAsync();
        Assert.Equal((AddonStatus.Loaded, "1.1.0", (string?)null), (row.Status, row.InstalledVersion, row.PendingVersion));
        Assert.Equal(Armed, await h.RulesAsync());
        Assert.Empty(await h.OpenNoticesAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_image_without_the_addon_marks_the_row_missing_and_the_next_one_with_it_reinstalls_it_and_shows_everything(DatabaseKind kind)
    {
        var (h, old) = await CreateOldAsync(kind, postgres);
        using var _ = h;
        await h.StartAsync("1.0.0", host => SeeAsync(host, old));
        var installed = await h.StateAsync();
        var before = await h.RowsAsync();

        var without = await h.StartAsync(null, LoadedAsync);

        Assert.Equal(("1.0.0 missing " + NotShipped, "youtube:"), without);
        var missing = await h.StateAsync();
        Assert.Equal((installed.Id, AddonStatus.Missing, NotShipped, true, "1.0.0", (string?)null, installed.ContentDigest),
            (missing.Id, missing.Status, missing.Reason, missing.Enabled, missing.InstalledVersion, missing.PendingVersion, missing.ContentDigest));
        // The rules, the candidate and the notices are ADDONS.md 9.2 (see the remarks of the class).
        var afterMissing = await h.RowsAsync();
        Assert.Equal(
            ["AddonState -1 +1", "AdminNotice -0 +3", "CleanupAuditEntry -0 +1", "CleanupCandidate -1 +1", "CleanupCandidateRule -1 +0", "CleanupRule -2 +2", AdminOfTheStart],
            afterMissing.ChangesSince(before));
        var notices = await h.OpenNoticesAsync();
        Assert.Equal(
            new[]
            {
                $"{Unavailable}|cleanup-rule:{old.MovieRule:D}|1", $"{Unavailable}|cleanup-rule:{old.ShowRule:D}|1",
                $"livetv.fillers_unavailable|{old.Channel:D}|1",
            }.Order(StringComparer.Ordinal),
            notices);

        var forward = await h.StartAsync("1.0.0", host => SeeAsync(host, old));

        AssertEverythingVisible("1.0.0", forward);
        Assert.Equal(["AddonState -1 +1", "SecurityAudit -0 +1", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(afterMissing));
        Assert.Equal(["AddonInstalled new ->1.0.0", "AddonInstalled reinstall ->1.0.0"], await h.AuditsAsync());
        Assert.Equal(installed.Id, (await h.StateAsync()).Id);
        Assert.Equal(Disarmed, await h.RulesAsync());
        Assert.Equal(notices, await h.OpenNoticesAsync());
    }

    /// <summary>The answer to "Delete data" of the addon; an accepted one returns after its job succeeded.</summary>
    private static async Task<(HttpStatusCode Status, string? Code)> DeleteDataAsync(ItemHost host)
    {
        const string password = "correct horse";
        await using (var context = await host.ContextAsync())
        {
            var hash = host.Host.Services.GetRequiredService<IPasswordHasher>().Hash(password);
            await context.Users.Where(u => u.Id == host.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.PasswordHash, hash), Ct);
        }
        using var response = await host.SendAsync(HttpMethod.Post, $"/addons/{VideoId}/delete-data", new { password });
        if (response.StatusCode != HttpStatusCode.Accepted)
            return (response.StatusCode, await ItemHost.CodeAsync(response));
        await host.WaitForJobAsync((await host.ReadAsync<Server.Api.JobAccepted>(response, HttpStatusCode.Accepted)).JobId);
        return (response.StatusCode, null);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Delete_data_of_the_missing_row_removes_row_and_folder_and_the_next_image_installs_the_addon_as_new(DatabaseKind kind)
    {
        using var h = await CreateAsync(kind, postgres);
        await h.StartAsync("1.0.0", LoadedAsync);
        var first = await h.StateAsync();

        var (deleted, afterwards) = await h.StartAsync(null, async host => (await DeleteDataAsync(host), await LoadedAsync(host)));

        Assert.Equal((HttpStatusCode.Accepted, (string?)null), deleted);
        Assert.Equal("no row", afterwards.Addon);
        Assert.False(Directory.Exists(h.AddonFolder));

        var forward = await h.StartAsync("1.0.0", LoadedAsync);

        Assert.Equal(("1.0.0 loaded", AllTypes), forward);
        Assert.NotEqual(first.Id, (await h.StateAsync()).Id);
        Assert.True(File.Exists(Path.Combine(h.AddonFolder, "1.0.0", "addon.json")));
        Assert.Equal(["AddonInstalled new ->1.0.0", "AddonDataDeleted  ->", "AddonInstalled new ->1.0.0"], await h.AuditsAsync());
        Assert.Empty(await h.OpenNoticesAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Delete_data_is_refused_while_no_type_serves_the_video_libraries_and_the_next_image_shows_everything(DatabaseKind kind)
    {
        var (h, old) = await CreateOldAsync(kind, postgres);
        using var _ = h;
        await h.StartAsync("1.0.0", host => SeeAsync(host, old));
        await h.StartAsync(null, LoadedAsync);
        var before = await h.RowsAsync();

        var refused = await h.StartAsync(null, DeleteDataAsync);

        Assert.Equal((HttpStatusCode.Conflict, "addon.data_in_use"), refused);
        // Every start without the type counts the filler notice up again.
        Assert.Equal(["AdminNotice -1 +1", AdminOfTheStart], (await h.RowsAsync()).ChangesSince(before));
        AssertEverythingVisible("1.0.0", await h.StartAsync("1.0.0", host => SeeAsync(host, old)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_restored_backup_without_the_row_gets_the_addon_installed_at_the_next_start(DatabaseKind kind)
    {
        var (h, old) = await CreateOldAsync(kind, postgres);
        using var _ = h;
        var archived = await h.RowsAsync();
        var archive = await BackupAsync(h.Db);
        await h.StartAsync("1.0.0", async host =>
        {
            await using var context = await host.ContextAsync();
            await context.UserItemStates.ExecuteDeleteAsync(Ct);
            return await context.Libraries.Where(l => l.Id == old.Movies).ExecuteUpdateAsync(s => s.SetProperty(l => l.Settings, "{}"), Ct);
        });

        await RestoreOkAsync(h.Db, archive);

        Assert.Equal(0, (await h.RowsAsync()).Count("AddonState"));
        Assert.False(Directory.Exists(h.AddonFolder));

        var seen = await h.StartAsync("1.0.0", host => SeeAsync(host, old));

        AssertEverythingVisible("1.0.0", seen);
        // The restore itself pauses a run for the rule with a pending candidate and resets the sign-ins of all three
        // archived users (reader, admin of the first start, system user) (D52, D105).
        Assert.Equal(["AddonState -0 +1", "AdminNotice -0 +2", "CleanupRun -0 +1", "Job -0 +1", "SecurityAudit -0 +2", "User -3 +4"],
            (await h.RowsAsync()).ChangesSince(archived));
        Assert.Equal(["AddonInstalled new ->1.0.0"], await h.AuditsAsync());
        Assert.False((await h.StateAsync()).RestorePending);
        Assert.Equal(Armed, await h.RulesAsync());
        Assert.Equal(["cleanup.restore_paused|cleanup:restore|1", "db.restored||1"], await h.OpenNoticesAsync());
    }
}
