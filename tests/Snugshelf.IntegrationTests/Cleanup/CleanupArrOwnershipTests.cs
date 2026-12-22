using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Api;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Data.Cleanup;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Integrations.Arr;
using Snugshelf.LibraryTypes.Video;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Cleanup;

/// <summary>
/// The Cleanup side of D145 through the real routes: the instance-change participant (DryRun of the rules that depend on
/// *arr ownership, only for libraries of the instance's kind; <c>cleanup.run_in_progress</c>; <c>arr.instance_busy</c>), the
/// arm check by coverage, and the safety of <c>inArrMonitored</c> for an entry without a fitting path mapping.
/// </summary>
public sealed class CleanupArrOwnershipTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Rig(ArrTestHost Running, string Movies, string Tv, Guid MovieLibrary, Guid ShowLibrary) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Running.DisposeAsync();
    }

    private async Task<Rig> StartAsync(DatabaseKind kind)
    {
        var running = await ArrTestHost.StartAsync(kind, postgres);
        var movies = running.Folder("movies");
        var tv = running.Folder("tv");
        var movieLibrary = await running.CreateLibraryAsync(LibraryTypeNames.Movies, movies);
        var showLibrary = await running.CreateLibraryAsync(LibraryTypeNames.Shows, tv);
        return new Rig(running, movies, tv, movieLibrary.Id, showLibrary.Id);
    }

    private static CleanupRule Rule(string name, CleanupAction action, CleanupScope scope, CleanupConditionNode conditions) => new()
    {
        Name = name, NameKey = User.NormalizeName(name), DryRun = false, ArmedAt = T0, GraceDays = 7, Action = action, Scope = scope,
        Conditions = CleanupConditions.Write(conditions), CreatedAt = T0, ChangedAt = T0,
    };

    private static CleanupConditionNode Monitored(bool value) => And(Leaf(CleanupConditionFields.ManagerMonitored, CleanupConditionOps.Equal, value));

    /// <summary>Two rules per library that depend on *arr (DeleteViaArr, inArrMonitored) and one movie rule that does not.</summary>
    private sealed record Rules(Guid MovieDelete, Guid MovieMonitored, Guid MoviePlain, Guid ShowDelete, Guid ShowMonitored)
    {
        public IReadOnlyList<Guid> All => [MovieDelete, MovieMonitored, MoviePlain, ShowDelete, ShowMonitored];
    }

    private static async Task<Rules> AddRulesAsync(Rig rig)
    {
        var rules = new (CleanupRule Rule, Guid Library)[]
        {
            (Rule("Movie delete", CleanupAction.DeleteViaManager, CleanupScope.Movie, And(AddedOver(30))), rig.MovieLibrary),
            (Rule("Movie monitored", CleanupAction.NotifyOnly, CleanupScope.Movie, Monitored(false)), rig.MovieLibrary),
            (Rule("Movie plain", CleanupAction.NotifyOnly, CleanupScope.Movie, And(AddedOver(30))), rig.MovieLibrary),
            (Rule("Show delete", CleanupAction.DeleteViaManager, CleanupScope.Show, And(AddedOver(30))), rig.ShowLibrary),
            (Rule("Show monitored", CleanupAction.NotifyOnly, CleanupScope.Show, Monitored(false)), rig.ShowLibrary),
        };
        await using var db = await rig.Running.ContextAsync();
        foreach (var (rule, library) in rules)
        {
            db.CleanupRules.Add(rule);
            db.CleanupRuleLibraries.Add(new CleanupRuleLibrary { RuleId = rule.Id, LibraryId = library });
        }
        await db.SaveChangesAsync(Ct);
        return new Rules(rules[0].Rule.Id, rules[1].Rule.Id, rules[2].Rule.Id, rules[3].Rule.Id, rules[4].Rule.Id);
    }

    /// <summary>The rules in DryRun with <c>cleanup.rule.arr_changed</c>, after arming all again for the next step.</summary>
    private static async Task<List<Guid>> ResetAndRearmAsync(Rig rig, Rules rules)
    {
        await using var db = await rig.Running.ContextAsync();
        var rows = await db.CleanupRules.Where(r => rules.All.Contains(r.Id)).ToListAsync(Ct);
        var reset = rows.Where(r => r.DryRun).Select(r =>
        {
            Assert.Equal(CleanupDryRunReasons.ArrChanged, r.DryRunReason);
            return r.Id;
        }).Order().ToList();
        var notices = await db.AdminNotices.Where(n => n.Code == CleanupDryRunReasons.ArrChanged).Select(n => n.Scope).ToListAsync(Ct);
        Assert.Equal(reset.Select(CleanupRuleTransitions.NoticeScope).Order(StringComparer.Ordinal), notices.Order(StringComparer.Ordinal));
        foreach (var row in rows)
        {
            row.DryRun = false;
            row.DryRunReason = null;
        }
        await db.AdminNotices.Where(n => n.Code == CleanupDryRunReasons.ArrChanged).ExecuteDeleteAsync(Ct);
        await db.SaveChangesAsync(Ct);
        return reset;
    }

    private static object Body(string name, string baseUrl, string from, string to, bool removeEntry = false) =>
        new { name, baseUrl, pathMappings = new[] { new ArrMapping(from, to) }, removeEntryAfterDelete = removeEntry };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Instance_changes_reset_the_arr_rules_of_their_kind_and_leave_the_other_kind_armed(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var running = rig.Running;
        var rules = await AddRulesAsync(rig);
        var movieRules = new[] { rules.MovieDelete, rules.MovieMonitored }.Order().ToList();
        var showRules = new[] { rules.ShowDelete, rules.ShowMonitored }.Order().ToList();
        async Task Put(Guid id, object body) => Assert.Equal(HttpStatusCode.OK, (await running.SendAsync(HttpMethod.Put, $"/integrations/arr/{id}", body)).StatusCode);

        var radarr = (await running.CreateInstanceAtAsync(ArrKind.Radarr, "radarr.test", new ArrMapping("/movies", rig.Movies))).Instance.Id;
        Assert.Equal(movieRules, await ResetAndRearmAsync(rig, rules));

        await Put(radarr, Body("Radarr", "http://radarr.test:7878", "/movies", rig.Movies));
        Assert.Equal(movieRules, await ResetAndRearmAsync(rig, rules));
        await Put(radarr, Body("Radarr", "http://radarr.test:7878", "/films", rig.Movies));
        Assert.Equal(movieRules, await ResetAndRearmAsync(rig, rules));
        await Put(radarr, Body("Radarr", "http://radarr.test:7878", "/films", rig.Movies, removeEntry: true));
        Assert.Equal(movieRules, await ResetAndRearmAsync(rig, rules));
        // A rename changes no ownership.
        await Put(radarr, Body("Radarr HD", "http://radarr.test:7878", "/films", rig.Movies, removeEntry: true));
        Assert.Empty(await ResetAndRearmAsync(rig, rules));

        var sonarr = (await running.CreateInstanceAtAsync(ArrKind.Sonarr, "sonarr.test", new ArrMapping("/tv", rig.Tv))).Instance.Id;
        Assert.Equal(showRules, await ResetAndRearmAsync(rig, rules));
        Assert.Equal(HttpStatusCode.NoContent, (await running.SendAsync(HttpMethod.Delete, $"/integrations/arr/{sonarr}")).StatusCode);
        Assert.Equal(showRules, await ResetAndRearmAsync(rig, rules));

        // While a run holds the lock: 409 and nothing changes.
        await using (var held = await running.Host.Services.GetRequiredService<IJobLock>().TryAcquireAsync(JobLockKeys.CleanupRun, Ct))
        {
            Assert.NotNull(held);
            Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.RunInProgress),
                await ArrTestHost.ProblemAsync(await running.SendAsync(HttpMethod.Put, $"/integrations/arr/{radarr}", Body("Radarr HD", "http://other.test", "/movies", rig.Movies))));
            Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.RunInProgress),
                await ArrTestHost.ProblemAsync(await running.SendAsync(HttpMethod.Delete, $"/integrations/arr/{radarr}")));
        }
        Assert.Empty(await ResetAndRearmAsync(rig, rules));

        Assert.Equal(HttpStatusCode.NoContent, (await running.SendAsync(HttpMethod.Delete, $"/integrations/arr/{radarr}")).StatusCode);
        Assert.Equal(movieRules, await ResetAndRearmAsync(rig, rules));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_sonarr_base_url_change_resets_the_series_rules_deletes_its_holdings_and_a_running_candidate_refuses_its_delete(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var running = rig.Running;
        var rules = await AddRulesAsync(rig);
        var sonarr = (await running.CreateInstanceAtAsync(ArrKind.Sonarr, "sonarr.test", new ArrMapping("/tv", rig.Tv))).Instance.Id;
        var radarr = (await running.CreateInstanceAtAsync(ArrKind.Radarr, "radarr.test", new ArrMapping("/movies", rig.Movies))).Instance.Id;
        await ResetAndRearmAsync(rig, rules);
        var series = ArrRows.Holding(sonarr, 7, DiscoverKind.Show, "1399", "121361", 4, [1], T0);
        var tvdbOnly = ArrRows.Holding(sonarr, 8, DiscoverKind.Show, null, "999", 4, [1], T0);
        var movie = ArrRows.Holding(radarr, 42, DiscoverKind.Movie, "603", null, 6, null, T0);
        await using (var db = await running.ContextAsync())
        {
            foreach (var holding in new[] { series, tvdbOnly, movie })
                holding.AddTo(db);
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(HttpStatusCode.OK, (await running.SendAsync(HttpMethod.Put, $"/integrations/arr/{sonarr}",
            Body("sonarr.test", "http://sonarr.test:8989/base", "/tv", rig.Tv))).StatusCode);

        Assert.Equal(new[] { rules.ShowDelete, rules.ShowMonitored }.Order(), await ResetAndRearmAsync(rig, rules));
        await using (var db = await running.ContextAsync())
        {
            Assert.Equal([movie.Holding.Id], await db.ExternalHoldings.AsNoTracking().Select(h => h.Id).ToListAsync(Ct));
            Assert.Equal([(movie.Holding.Id, "tmdb", "603")],
                (await db.ExternalHoldingCatalogueIds.AsNoTracking().ToListAsync(Ct)).Select(i => (i.HoldingId, i.Provider, i.Key)));
        }

        Guid candidateId;
        await using (var db = await running.ContextAsync())
        {
            var show = new Item
            {
                LibraryId = rig.ShowLibrary, Kind = VideoKinds.Show, Title = "Thrones", SortTitle = "Thrones", AddedAt = T0, AddedAtSource = AddedAtSource.Scan,
                CreatedAt = T0, UpdatedAt = T0,
            };
            var candidate = new CleanupCandidate
            {
                ItemId = show.Id, LibraryId = rig.ShowLibrary, State = CleanupCandidateState.Executing, Action = CleanupAction.DeleteViaManager,
                Step = CleanupStep.FilesDeleting, DeleteAt = T0, CreatedAt = T0, ChangedAt = T0,
                FilesDeleted = CleanupFiles.Write([new CleanupDeletedFile(Guid.CreateVersion7(), Path.Combine(rig.Tv, "Thrones", "S01E01.mkv"), 5, "711", sonarr, "7")]),
            };
            db.AddRange(show, candidate);
            await db.SaveChangesAsync(Ct);
            candidateId = candidate.Id;
        }
        Assert.Equal((HttpStatusCode.Conflict, ArrInstanceCodes.InstanceBusy),
            await ArrTestHost.ProblemAsync(await running.SendAsync(HttpMethod.Delete, $"/integrations/arr/{sonarr}")));
        Assert.Empty(await ResetAndRearmAsync(rig, rules));
        await using (var db = await running.ContextAsync())
        {
            Assert.True(await db.ExternalServices.AnyAsync(s => s.Id == sonarr, Ct));
            Assert.Equal(CleanupCandidateState.Executing, (await db.CleanupCandidates.AsNoTracking().SingleAsync(c => c.Id == candidateId, Ct)).State);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_an_instance_an_executing_candidate_deleted_files_through_is_refused(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var running = rig.Running;
        var radarr = (await running.CreateInstanceAtAsync(ArrKind.Radarr, "radarr.test", new ArrMapping("/movies", rig.Movies))).Instance.Id;
        var radarr4K = (await running.CreateInstanceAtAsync(ArrKind.Radarr, "radarr4k.test", new ArrMapping("/movies", rig.Movies))).Instance.Id;
        var rules = await AddRulesAsync(rig);
        Guid candidateId;
        await using (var db = await running.ContextAsync())
        {
            var item = new Item
            {
                LibraryId = rig.MovieLibrary, Kind = VideoKinds.Movie, Title = "Dune", SortTitle = "Dune", AddedAt = T0, AddedAtSource = AddedAtSource.Scan,
                CreatedAt = T0, UpdatedAt = T0,
            };
            var candidate = new CleanupCandidate
            {
                ItemId = item.Id, LibraryId = rig.MovieLibrary, State = CleanupCandidateState.Executing, Action = CleanupAction.DeleteViaManager,
                Step = CleanupStep.FilesDeleting, DeleteAt = T0, CreatedAt = T0, ChangedAt = T0,
                FilesDeleted = CleanupFiles.Write([new CleanupDeletedFile(Guid.CreateVersion7(), Path.Combine(rig.Movies, "Dune (2021)", "Dune.mkv"), 5, "611", radarr4K, "61")]),
            };
            db.AddRange(item, candidate);
            await db.SaveChangesAsync(Ct);
            candidateId = candidate.Id;
        }

        Assert.Equal((HttpStatusCode.Conflict, ArrInstanceCodes.InstanceBusy),
            await ArrTestHost.ProblemAsync(await running.SendAsync(HttpMethod.Delete, $"/integrations/arr/{radarr4K}")));
        // Refused: nothing saved, the armed rules stay armed.
        Assert.Empty(await ResetAndRearmAsync(rig, rules));
        // The other instance is not referenced; deleting it resets the movie rules.
        Assert.Equal(HttpStatusCode.NoContent, (await running.SendAsync(HttpMethod.Delete, $"/integrations/arr/{radarr}")).StatusCode);
        Assert.Equal(new[] { rules.MovieDelete, rules.MovieMonitored }.Order(), await ResetAndRearmAsync(rig, rules));

        await using (var db = await running.ContextAsync())
            await db.CleanupCandidates.Where(c => c.Id == candidateId).ExecuteUpdateAsync(u => u.SetProperty(c => c.State, CleanupCandidateState.Deleted), Ct);
        Assert.Equal(HttpStatusCode.NoContent, (await running.SendAsync(HttpMethod.Delete, $"/integrations/arr/{radarr4K}")).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Arming_DeleteViaArr_needs_an_instance_covering_the_library(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var running = rig.Running;
        var created = await running.ReadAsync<CleanupRuleView>(await running.SendAsync(HttpMethod.Post, "/cleanup/rules", new CleanupRuleInput(
            Name: "Via arr", Scope: CleanupScope.Movie, Action: CleanupAction.DeleteViaManager, LibraryIds: [rig.MovieLibrary], Conditions: And(AddedOver(30)))),
            HttpStatusCode.Created);
        async Task<(HttpStatusCode, string)> ArmAsync() => await ArrTestHost.ProblemAsync(await running.SendAsync(HttpMethod.Post, $"/cleanup/rules/{created.Id}/arm"));

        Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.RuleArrMissing), await ArmAsync());
        // A Radarr whose root folder (/movies) maps elsewhere covers nothing here.
        var elsewhere = running.Folder("elsewhere");
        var radarr = (await running.CreateInstanceAtAsync(ArrKind.Radarr, "radarr.test", new ArrMapping("/movies", elsewhere))).Instance.Id;
        Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.RuleArrMissing), await ArmAsync());
        // Not covered while the only Radarr is down: cannot tell.
        running.Arr.DownHosts["radarr.test"] = true;
        Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.ArrUnavailable), await ArmAsync());
        running.Arr.DownHosts.Clear();

        Assert.Equal(HttpStatusCode.OK, (await running.SendAsync(HttpMethod.Put, $"/integrations/arr/{radarr}", Body("Radarr", "http://radarr.test", "/movies", rig.Movies))).StatusCode);
        var armed = await running.ReadAsync<CleanupRuleView>(await running.SendAsync(HttpMethod.Post, $"/cleanup/rules/{created.Id}/arm"), HttpStatusCode.OK);
        Assert.False(armed.DryRun);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_entry_without_a_fitting_path_mapping_makes_inArrMonitored_unknown_and_gives_no_candidate(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var running = rig.Running;
        running.Arr.UseSharedFolderFixtures();
        // Radarr 4K knows Dune (movie 61, not monitored) under /movies, but its only mapping is for /films.
        var radarr4K = (await running.CreateInstanceAtAsync(ArrKind.Radarr, "radarr4k.test", new ArrMapping("/films", rig.Movies))).Instance.Id;
        var rule = Rule("Trash unmonitored", CleanupAction.MoveToTrash, CleanupScope.Movie, Monitored(false));
        Guid itemId;
        await using (var db = await running.ContextAsync())
        {
            var item = new Item
            {
                LibraryId = rig.MovieLibrary, Kind = VideoKinds.Movie, Title = "Dune", SortTitle = "Dune", AddedAt = T0, AddedAtSource = AddedAtSource.Scan,
                CreatedAt = T0, UpdatedAt = T0,
            };
            var version = new MediaVersion { ItemId = item.Id };
            db.AddRange(item, version, new ExternalId { ItemId = item.Id, Provider = "tmdb", Value = "438631" },
                new MediaFile { MediaVersionId = version.Id, Path = Path.Combine(rig.Movies, "Dune (2021)", "Dune (2021) - 2160p.mkv"), Size = 31000000061, MTime = T0 },
                rule, new CleanupRuleLibrary { RuleId = rule.Id, LibraryId = rig.MovieLibrary });
            await db.SaveChangesAsync(Ct);
            itemId = item.Id;
        }
        var matcher = running.Host.Services.GetRequiredService<CleanupMatcher>();
        var conditions = CleanupConditions.Parse(rule.Conditions);

        var unknown = Assert.Single(await matcher.EvaluateAsync(new CleanupRuleShape(rule, conditions, [rig.MovieLibrary], []), null, _ => true, Ct));
        Assert.Equal((itemId, false, true), (unknown.Unit.Item.Id, unknown.Verdict.Matched, unknown.Verdict.Unknown));
        Assert.Empty(await matcher.MatchAsync(rule, null, Ct));

        // With the fitting mapping, Radarr 4K owns the file through the exact path and its movie is not monitored: a candidate.
        Assert.Equal(HttpStatusCode.OK, (await running.SendAsync(HttpMethod.Put, $"/integrations/arr/{radarr4K}", Body("Radarr 4K", "http://radarr4k.test", "/movies", rig.Movies))).StatusCode);
        Assert.Equal([itemId], (await matcher.MatchAsync(rule, null, Ct)).Select(m => m.ItemId));
    }
}
