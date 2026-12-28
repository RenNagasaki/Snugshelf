using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Repositories;
using Snugshelf.Server.Timers;
using static Snugshelf.IntegrationTests.Addons.Repositories.TestIndexes;

namespace Snugshelf.IntegrationTests.Addons.Repositories;

/// <summary>
/// The job <c>addon-update-check</c>, its timer and the update resolver (work package scope item 11, criterion
/// "Update check"). Both providers.
/// </summary>
public sealed class UpdateCheckTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_newest_compatible_entry_sets_the_update_and_raises_update_available(DatabaseKind kind)
    {
        await using var h = await RepositoryHost.StartAsync(kind, postgres);
        h.Web.Serve(RepositoryHost.IndexUrl, Index("R", [],
            Entry("org.example.books", "1.2.0"),
            Entry("org.example.books", "1.5.0", minServerVersion: "0.0.1"),
            Entry("org.example.books", "2.0.0", contract: ">=2.0 <3"),
            Entry("org.example.books", "1.9.0", minServerVersion: "999.0.0")));
        var repository = await h.AddRepositoryAsync();
        await h.AddStateAsync("org.example.books", "1.0.0");

        var job = await h.RunUpdateCheckAsync();

        var row = await h.StateAsync("org.example.books");
        Assert.Equal(("1.5.0", (Guid?)repository), (row.UpdateVersion, row.UpdateRepositoryId));
        Assert.NotNull(row.UpdateCheckedAt);
        var notice = Assert.Single(await h.NoticesAsync(AddonErrors.UpdateAvailable));
        Assert.Equal(("org.example.books", AdminNoticeSeverity.Info), (notice.Scope, notice.Severity));
        Assert.Equal(new Dictionary<string, long> { ["failed"] = 0, ["repositories"] = 1, ["updates"] = 1 }, JobResults.Read(job.Result));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Incompatible_entries_versions_not_above_the_pending_one_skipped_rows_and_first_party_rows_updated_only_by_the_bundle_get_no_update(DatabaseKind kind)
    {
        await using var h = await RepositoryHost.StartAsync(kind, postgres);
        h.Web.Serve(RepositoryHost.IndexUrl, Index("R", [],
            Entry("org.example.contract", "2.0.0", contract: ">=2.0 <3"),
            Entry("org.example.server", "2.0.0", minServerVersion: "999.0.0"),
            Entry("org.example.pending", "1.5.0"),
            Entry("org.example.removing", "2.0.0"),
            Entry("org.example.missing", "2.0.0"),
            Entry("snugshelf.video", "2.0.0")));
        await h.AddRepositoryAsync();
        await h.AddStateAsync("org.example.contract", "1.0.0");
        await h.AddStateAsync("org.example.server", "1.0.0");
        await h.AddStateAsync("org.example.pending", "1.0.0", pending: "1.5.0");
        await h.AddStateAsync("org.example.removing", "1.0.0", removePending: true);
        await h.AddStateAsync("org.example.missing", "1.0.0", folder: false);

        var job = await h.RunUpdateCheckAsync();

        await using var db = await h.DbAsync();
        var bundled = await db.AddonStates.AsNoTracking().SingleAsync(a => a.AddonId == AddonFixtures.VideoId, Ct);
        Assert.Equal(AddonStatus.Loaded, bundled.Status);
        Assert.All(await db.AddonStates.AsNoTracking().ToListAsync(Ct), r => Assert.Equal(((string?)null, (Guid?)null), (r.UpdateVersion, r.UpdateRepositoryId)));
        Assert.Empty(await h.NoticesAsync(AddonErrors.UpdateAvailable));
        Assert.Equal(0L, JobResults.Read(job.Result)!["updates"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unreachable_repository_records_its_error_and_raises_repository_unreachable(DatabaseKind kind)
    {
        await using var h = await RepositoryHost.StartAsync(kind, postgres);
        h.Web.Serve(RepositoryHost.IndexUrl, Index("R", []));
        var repository = await h.AddRepositoryAsync();
        h.Web.Remove(RepositoryHost.IndexUrl);

        var job = await h.RunUpdateCheckAsync();

        await using (var db = await h.DbAsync())
        {
            var row = await db.AddonRepositories.AsNoTracking().SingleAsync(Ct);
            Assert.Equal("The server answered HTTP 404.", row.LastError);
        }
        var notice = Assert.Single(await h.NoticesAsync(AddonErrors.RepositoryUnreachable));
        Assert.Equal((repository.ToString("D"), AdminNoticeSeverity.Warning), (notice.Scope, notice.Severity));
        Assert.Equal(new Dictionary<string, long> { ["failed"] = 1, ["repositories"] = 1, ["updates"] = 0 }, JobResults.Read(job.Result));

        h.Web.Serve(RepositoryHost.IndexUrl, Index("R", []));
        await h.RunUpdateCheckAsync();

        await using (var db = await h.DbAsync())
            Assert.Null((await db.AddonRepositories.AsNoTracking().SingleAsync(Ct)).LastError);
        Assert.Empty(await h.NoticesAsync(AddonErrors.RepositoryUnreachable));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_update_that_disappears_from_the_index_is_cleared_with_its_notice(DatabaseKind kind)
    {
        await using var h = await RepositoryHost.StartAsync(kind, postgres);
        h.Web.Serve(RepositoryHost.IndexUrl, Index("R", [], Entry("org.example.books", "1.5.0")));
        await h.AddRepositoryAsync();
        await h.AddStateAsync("org.example.books", "1.0.0");
        await h.RunUpdateCheckAsync();
        h.Web.Serve(RepositoryHost.IndexUrl, Index("R", []));

        await h.RunUpdateCheckAsync();

        var row = await h.StateAsync("org.example.books");
        Assert.Equal(((string?)null, (Guid?)null), (row.UpdateVersion, row.UpdateRepositoryId));
        Assert.Empty(await h.NoticesAsync(AddonErrors.UpdateAvailable));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_update_from_a_repository_that_failed_this_run_is_kept(DatabaseKind kind)
    {
        await using var h = await RepositoryHost.StartAsync(kind, postgres);
        h.Web.Serve(RepositoryHost.IndexUrl, Index("R", [], Entry("org.example.books", "1.5.0")));
        var repository = await h.AddRepositoryAsync();
        await h.AddStateAsync("org.example.books", "1.0.0");
        await h.RunUpdateCheckAsync();
        h.Web.Remove(RepositoryHost.IndexUrl);

        var job = await h.RunUpdateCheckAsync();

        var row = await h.StateAsync("org.example.books");
        Assert.Equal(("1.5.0", (Guid?)repository), (row.UpdateVersion, row.UpdateRepositoryId));
        Assert.Single(await h.NoticesAsync(AddonErrors.UpdateAvailable));
        Assert.Equal(1L, JobResults.Read(job.Result)!["updates"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_timer_enqueues_the_check_only_while_a_repository_exists(DatabaseKind kind)
    {
        await using var h = await RepositoryHost.StartAsync(kind, postgres);
        var timer = h.Service<IEnumerable<IScheduledTimer>>().Single(t => t.Name == AddonUpdateCheckTimer.TimerName);

        await timer.RunAsync(Ct);
        var withoutRepository = await CheckJobsAsync(h);
        h.Web.Serve(RepositoryHost.IndexUrl, Index("R", []));
        await h.AddRepositoryAsync();
        await timer.RunAsync(Ct);

        Assert.Equal((0, 1, "0 5 * * *"), (withoutRepository, await CheckJobsAsync(h), timer.Cron));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Resolving_an_update_returns_the_source_of_UpdateVersion_or_no_update(DatabaseKind kind)
    {
        await using var h = await RepositoryHost.StartAsync(kind, postgres);
        h.Web.Serve(RepositoryHost.IndexUrl, Index("R", [], Entry("org.example.books", "1.5.0")));
        var repository = await h.AddRepositoryAsync();
        await h.AddStateAsync("org.example.books", "1.0.0");
        await h.AddStateAsync("org.example.music", "1.0.0");
        await h.RunUpdateCheckAsync();
        var service = h.Service<IAddonUpdateService>();

        var update = await service.ResolveAsync("org.example.books", Ct);
        var none = await service.ResolveAsync("org.example.music", Ct);
        var unknown = await service.ResolveAsync("org.example.unknown", Ct);
        h.Web.Serve(RepositoryHost.IndexUrl, Index("R", []));
        var gone = await service.ResolveAsync("org.example.books", Ct);

        var source = update.Value!;
        Assert.Equal((repository, "1.5.0", "https://repo.example.org/pkg/org.example.books-1.5.0.snugaddon", new string('a', 64), 1234L, "repo.example.org"),
            (source.RepositoryId, source.Version, source.Url, source.Sha256, source.Size, source.Target.IndexHost));
        Assert.Equal((409, "addon.no_update"), (none.Problem!.Status, none.Problem.Code));
        Assert.Equal((404, "addon.not_found"), (unknown.Problem!.Status, unknown.Problem.Code));
        Assert.Equal((409, "addon.no_update"), (gone.Problem!.Status, gone.Problem.Code));
    }

    private static async Task<int> CheckJobsAsync(RepositoryHost h)
    {
        await using var db = await h.DbAsync();
        return await db.Jobs.CountAsync(j => j.Kind == JobKinds.AddonUpdateCheck, Ct);
    }
}
