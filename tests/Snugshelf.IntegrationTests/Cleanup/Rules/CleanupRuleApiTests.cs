using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Actions;
using Snugshelf.Cleanup.Api;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.Data.Cleanup;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Cleanup.Rules;

/// <summary>Regel-API (m4-rules) auf beiden Providern: CRUD mit allen Codes, arm/disarm (D19, Aktion), PUT einer scharfen Regel, Lauf-Lock, run, Vorschau, Vorlagen.</summary>
public sealed class CleanupRuleApiTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Fake-Aktion für <c>DeleteFiles</c> mit festem Code aus <c>CheckArmAsync</c> (Review M-6, nicht gegen den Platzhalter).</summary>
    private sealed class RefusingAction : ICleanupAction
    {
        public const string Code = CleanupErrors.RuleReadOnlyMount;

        public CleanupAction Action => CleanupAction.DeleteFiles;

        public Task<string?> CheckArmAsync(CleanupArmContext context, CancellationToken cancellationToken) => Task.FromResult<string?>(Code);

        public Task<CleanupPlan> PrepareAsync(CleanupExecution execution, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CleanupStepResult> ExecuteStepAsync(CleanupExecution execution, CleanupPlan plan, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private static Task<ItemHost> StartAsync(DatabaseKind kind, PostgresFixture postgres) =>
        ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<ICleanupAction, RefusingAction>());

    private static CleanupRuleInput Valid(Guid library, string name = "Alt", CleanupConditionNode? conditions = null, CleanupAction action = CleanupAction.NotifyOnly) =>
        new(Name: name, Scope: CleanupScope.Movie, Action: action, LibraryIds: [library], Conditions: conditions ?? And(AddedOver(30)));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Create_update_delete_with_every_error_code(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var user = await host.AddUserAsync();

        var created = await host.CreateRuleAsync(Valid(movies.Id) with { Schedule = "0 5 * * *", Users = [new CleanupRuleUserView(user, CleanupRuleUserMode.Exclude)] });
        Assert.True(created.DryRun);
        Assert.Null(created.ArmedAt);
        Assert.Equal([movies.Id], created.LibraryIds);
        Assert.Equal(("0 5 * * *", 7, true), (created.Schedule, created.GraceDays, created.ExcludeGuests));
        Assert.Equal([new CleanupRuleUserView(user, CleanupRuleUserMode.Exclude)], created.Users);

        async Task Bad(CleanupRuleInput input, string code, HttpStatusCode status = HttpStatusCode.BadRequest) =>
            Assert.Equal(code, await ProblemCodeAsync(await host.SendJsonAsync(HttpMethod.Post, "/cleanup/rules", input), status));

        await Bad(Valid(movies.Id, name: "  "), CleanupErrors.RuleNameInvalid);
        await Bad(Valid(movies.Id, name: new string('x', CleanupRule.MaxNameLength + 1)), CleanupErrors.RuleNameInvalid);
        await Bad(Valid(movies.Id, name: "ALT"), CleanupErrors.RuleNameTaken, HttpStatusCode.Conflict);
        await Bad(Valid(movies.Id, "B") with { Scope = null }, CleanupErrors.RuleScopeInvalid);
        await Bad(Valid(movies.Id, "B") with { Scope = CleanupScope.Show }, CleanupErrors.RuleScopeInvalid);
        await Bad(new CleanupRuleInput(Name: "B", Scope: CleanupScope.Episode, Action: CleanupAction.NotifyOnly, LibraryIds: [movies.Id, shows.Id]),
            CleanupErrors.RuleScopeInvalid);
        await Bad(Valid(movies.Id, "B") with { Action = null }, CleanupErrors.RuleActionInvalid);
        await Bad(Valid(movies.Id, "B", And(Leaf(CleanupConditionFields.DiskFreePercent, CleanupConditionOps.Less, 10)), CleanupAction.MoveToTrash),
            CleanupErrors.RuleActionInvalid);
        await Bad(Valid(movies.Id, "B") with { Schedule = "jeden Tag" }, CleanupErrors.RuleScheduleInvalid);
        await Bad(Valid(movies.Id, "B") with { LibraryIds = [] }, CleanupErrors.RuleLibraryInvalid);
        await Bad(Valid(movies.Id, "B") with { LibraryIds = [Guid.CreateVersion7()] }, CleanupErrors.RuleLibraryInvalid);
        await Bad(Valid(movies.Id, "B") with { Users = [new CleanupRuleUserView(Guid.CreateVersion7(), CleanupRuleUserMode.Include)] }, CleanupErrors.RuleUserInvalid);
        await Bad(Valid(movies.Id, "B") with { UserSet = CleanupUserSet.Explicit }, CleanupErrors.RuleUserInvalid);
        await Bad(Valid(movies.Id, "B") with { MaxItemsPerRun = 0 }, CleanupErrors.RuleLimitsInvalid);
        await Bad(Valid(movies.Id, "B") with { MaxBytesPerRun = -1 }, CleanupErrors.RuleLimitsInvalid);
        await Bad(Valid(movies.Id, "B") with { GraceDays = -1 }, CleanupErrors.RuleLimitsInvalid);

        // Bedingungen: Pfad zeigt auf den Fehler, Ausschluss und Auslöser nur oben im "and" (Review M-3), hasNewerVersion nur bei MediaVersion.
        var unknownField = await host.SendJsonAsync(HttpMethod.Post, "/cleanup/rules",
            Valid(movies.Id, "B", And(AddedOver(1), new CleanupConditionNode(Field: "weird", Op: ">"))));
        Assert.Equal(CleanupErrors.RuleConditionInvalid, await ProblemCodeAsync(unknownField, HttpStatusCode.BadRequest));
        Assert.Equal("children[1].field", (await ProblemAsync(unknownField)).GetProperty("path").GetString());
        var hiddenExclusion = await host.SendJsonAsync(HttpMethod.Post, "/cleanup/rules",
            Valid(movies.Id, "B", And(Or(AddedOver(1), Leaf(CleanupConditionFields.Tag, CleanupConditionOps.NotIn, new[] { "archiv" })))));
        Assert.Equal(CleanupErrors.RuleConditionInvalid, await ProblemCodeAsync(hiddenExclusion, HttpStatusCode.BadRequest));
        Assert.Equal("children[0].children[1]", (await ProblemAsync(hiddenExclusion)).GetProperty("path").GetString());
        await Bad(Valid(movies.Id, "B", Or(AddedOver(1), Leaf(CleanupConditionFields.DiskFreePercent, CleanupConditionOps.Less, 5))), CleanupErrors.RuleConditionInvalid);
        await Bad(Valid(movies.Id, "B", And(Leaf(CleanupConditionFields.HasNewerVersion, CleanupConditionOps.Equal, true))), CleanupErrors.RuleConditionInvalid);
        // Oben im "and" sind beide erlaubt.
        var allowed = await host.CreateRuleAsync(Valid(movies.Id, "Archiv", And(AddedOver(1), Leaf(CleanupConditionFields.Tag, CleanupConditionOps.NotIn, new[] { "archiv" }),
            Leaf(CleanupConditionFields.DiskFreePercent, CleanupConditionOps.Less, 5))));
        Assert.Equal(3, allowed.Conditions.Children!.Count);

        // PUT: Version Pflicht (request.invalid), falsche Version → item.conflict, nur gesetzte Felder.
        Assert.Equal("request.invalid", await ProblemCodeAsync(
            await host.SendJsonAsync(HttpMethod.Put, $"/cleanup/rules/{created.Id}", new CleanupRuleInput(GraceDays: 3)), HttpStatusCode.BadRequest));
        Assert.Equal("item.conflict", await ProblemCodeAsync(
            await host.SendJsonAsync(HttpMethod.Put, $"/cleanup/rules/{created.Id}", new CleanupRuleInput(GraceDays: 3, Version: created.Version + 5)), HttpStatusCode.Conflict));
        var updated = await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Put, $"/cleanup/rules/{created.Id}",
            new CleanupRuleInput(GraceDays: 3, Users: [], Version: created.Version)));
        Assert.Equal((3, "0 5 * * *", "Alt"), (updated.GraceDays, updated.Schedule, updated.Name));
        Assert.Empty(updated.Users);
        Assert.True(updated.Version > created.Version);
        Assert.Equal(CleanupErrors.RuleNameTaken, await ProblemCodeAsync(await host.SendJsonAsync(HttpMethod.Put, $"/cleanup/rules/{created.Id}",
            new CleanupRuleInput(Name: "archiv", Version: updated.Version)), HttpStatusCode.Conflict));
        Assert.Equal(CleanupErrors.RuleNotFound, await ProblemCodeAsync(await host.SendJsonAsync(HttpMethod.Put, $"/cleanup/rules/{Guid.CreateVersion7()}",
            new CleanupRuleInput(Version: 1)), HttpStatusCode.NotFound));

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendJsonAsync(HttpMethod.Delete, $"/cleanup/rules/{created.Id}")).StatusCode);
        Assert.Equal(CleanupErrors.RuleNotFound, await ProblemCodeAsync(await host.SendJsonAsync(HttpMethod.Delete, $"/cleanup/rules/{created.Id}"), HttpStatusCode.NotFound));
        Assert.Equal(CleanupErrors.RuleNotFound, await ProblemCodeAsync(await host.SendJsonAsync(HttpMethod.Get, $"/cleanup/rules/{created.Id}"), HttpStatusCode.NotFound));
        // Nur Admins.
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(HttpMethod.Post, "/cleanup/rules", new { name = "x" }, userId: user)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(HttpMethod.Get, "/cleanup/rules/vocabulary", userId: user)).StatusCode);

        // Vokabular: dieselbe Tabelle wie die Prüfung, Scopes als Text wie im Regel-DTO.
        var vocabulary = System.Text.Json.Nodes.JsonNode.Parse(await (await host.SendAsync(HttpMethod.Get, "/cleanup/rules/vocabulary")).Content.ReadAsStringAsync(Ct))!;
        var newer = vocabulary["fields"]!.AsArray().Single(f => (string?)f!["field"] == CleanupConditionFields.HasNewerVersion)!;
        Assert.Equal(("bool", "mediaVersion", true), ((string?)newer["valueKind"], (string?)newer["scopes"]![0], (bool?)newer["versionOnly"]));
        Assert.Equal(CleanupConditions.MaxNodes, (int?)vocabulary["limits"]!["maxNodes"]);
        Assert.Equal(CleanupConditions.Vocabulary.Fields.Count, vocabulary["fields"]!.AsArray().Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Limits_can_be_cleared_and_clearing_sends_an_armed_rule_to_dry_run(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var rule = await host.CreateRuleAsync(Valid(movies.Id) with { MaxItemsPerRun = 5, MaxBytesPerRun = 1_000 });
        rule = await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/arm"));
        Assert.False(rule.DryRun);

        async Task<string> Bad(CleanupRuleInput input) =>
            await ProblemCodeAsync(await host.SendJsonAsync(HttpMethod.Put, $"/cleanup/rules/{rule.Id}", input), HttpStatusCode.BadRequest);
        Assert.Equal(CleanupErrors.RuleLimitsInvalid, await Bad(new CleanupRuleInput(MaxItemsPerRun: 3, ClearMaxItemsPerRun: true, Version: rule.Version)));
        Assert.Equal(CleanupErrors.RuleLimitsInvalid, await Bad(new CleanupRuleInput(MaxBytesPerRun: 3, ClearMaxBytesPerRun: true, Version: rule.Version)));

        // null = unverändert, false = unverändert.
        var kept = await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Put, $"/cleanup/rules/{rule.Id}",
            new CleanupRuleInput(Name: "Neu", ClearMaxItemsPerRun: false, Version: rule.Version)));
        Assert.Equal((5, 1_000L, false), (kept.MaxItemsPerRun, kept.MaxBytesPerRun, kept.DryRun));

        var cleared = await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Put, $"/cleanup/rules/{rule.Id}",
            new CleanupRuleInput(ClearMaxItemsPerRun: true, Version: kept.Version)));
        Assert.Equal(((int?)null, (long?)1_000, true, CleanupDryRunReasons.Changed), (cleared.MaxItemsPerRun, cleared.MaxBytesPerRun, cleared.DryRun, cleared.DryRunReason));

        var both = await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Put, $"/cleanup/rules/{rule.Id}",
            new CleanupRuleInput(ClearMaxBytesPerRun: true, Version: cleared.Version)));
        Assert.Equal(((int?)null, (long?)null), (both.MaxItemsPerRun, both.MaxBytesPerRun));
        var stored = await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Get, $"/cleanup/rules/{rule.Id}"));
        Assert.Equal(((int?)null, (long?)null), (stored.MaxItemsPerRun, stored.MaxBytesPerRun));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Arm_needs_history_baseline_and_passes_the_action_code(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var other = await host.CreateLibraryAsync("More", ItemHost.Movies, host.Folder("more"));
        var history = await host.CreateRuleAsync(Valid(movies.Id, conditions: And(WatchedByAll())) with { LibraryIds = [movies.Id, other.Id] });

        var missing = await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{history.Id}/arm");
        Assert.Equal(CleanupErrors.RuleHistoryBaselineMissing, await ProblemCodeAsync(missing, HttpStatusCode.Conflict));
        var listed = (await ProblemAsync(missing)).GetProperty("libraries").EnumerateArray().Select(e => Guid.Parse(e.GetString()!)).Order().ToList();
        Assert.Equal(new[] { movies.Id, other.Id }.Order(), listed);

        await using (var db = await host.ContextAsync())
        {
            await db.Libraries.Where(l => l.Id == movies.Id).ExecuteUpdateAsync(u => u.SetProperty(l => l.HistoryBaselineAt, DateTimeOffset.UtcNow), Ct);
        }
        var stillMissing = await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{history.Id}/arm");
        Assert.Equal([other.Id], (await ProblemAsync(stillMissing)).GetProperty("libraries").EnumerateArray().Select(e => Guid.Parse(e.GetString()!)));
        await using (var db = await host.ContextAsync())
        {
            await db.Libraries.Where(l => l.Id == other.Id).ExecuteUpdateAsync(u => u.SetProperty(l => l.HistoryBaselineAt, DateTimeOffset.UtcNow), Ct);
        }
        var armed = await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{history.Id}/arm"));
        Assert.False(armed.DryRun);
        Assert.NotNull(armed.ArmedAt);

        // Ohne Historien-Bedingung keine Baseline nötig; die Aktion entscheidet mit ihrem eigenen Code.
        var refusing = await host.CreateRuleAsync(Valid(movies.Id, "Löschen", action: CleanupAction.DeleteFiles));
        Assert.Equal(RefusingAction.Code, await ProblemCodeAsync(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{refusing.Id}/arm"), HttpStatusCode.Conflict));
        Assert.True((await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Get, $"/cleanup/rules/{refusing.Id}"))).DryRun);

        // Feste Auswahl mit gesperrtem User → nicht scharf.
        var disabled = await host.AddActiveUserAsync(movies.Id, disabled: true);
        var fixedSet = await host.CreateRuleAsync(Valid(movies.Id, "Fest") with
        {
            UserSet = CleanupUserSet.Explicit, Users = [new CleanupRuleUserView(disabled, CleanupRuleUserMode.Include)],
        });
        Assert.Equal(CleanupErrors.RuleUserInvalid, await ProblemCodeAsync(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{fixedSet.Id}/arm"), HttpStatusCode.Conflict));
        Assert.Equal(CleanupErrors.RuleNotFound, await ProblemCodeAsync(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{Guid.CreateVersion7()}/arm"), HttpStatusCode.NotFound));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Changing_an_armed_rule_sends_it_to_dry_run_and_releases_its_candidates(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var film = (await host.AddMoviesAsync(movies.Id, 1))[0];
        var rule = await host.CreateRuleAsync(Valid(movies.Id));
        rule = await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/arm"));
        var candidate = new CleanupCandidate
        {
            ItemId = film.Id, LibraryId = movies.Id, DeleteAt = DateTimeOffset.UtcNow.AddDays(7), Action = CleanupAction.NotifyOnly,
            CreatedAt = DateTimeOffset.UtcNow, ChangedAt = DateTimeOffset.UtcNow,
        };
        await using (var db = await host.ContextAsync())
        {
            db.CleanupCandidates.Add(candidate);
            db.CleanupCandidateRules.Add(new CleanupCandidateRule { CandidateId = candidate.Id, RuleId = rule.Id });
            await db.SaveChangesAsync(Ct);
        }

        // Nur Name, Enabled, Schedule: bleibt scharf.
        rule = await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Put, $"/cleanup/rules/{rule.Id}",
            new CleanupRuleInput(Name: "Neu", Enabled: false, Schedule: "0 6 * * *", Version: rule.Version)));
        Assert.False(rule.DryRun);

        var received = new List<CleanupCandidateChanged>();
        using var subscription = host.Host.Services.GetRequiredService<IEventBus>().Subscribe<CleanupCandidateChanged>(e =>
        {
            lock (received)
                received.Add(e);
        });
        var changed = await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Put, $"/cleanup/rules/{rule.Id}",
            new CleanupRuleInput(GraceDays: 14, Version: rule.Version)));
        Assert.Equal((true, CleanupDryRunReasons.Changed, (DateTimeOffset?)null), (changed.DryRun, changed.DryRunReason, changed.ArmedAt));
        await using (var db = await host.ContextAsync())
        {
            Assert.False(await db.CleanupCandidateRules.AnyAsync(l => l.RuleId == rule.Id, Ct));
            var stored = await db.CleanupCandidates.SingleAsync(c => c.Id == candidate.Id, Ct);
            Assert.Equal((CleanupCandidateState.Released, CleanupReleaseReasons.Rule), (stored.State, stored.ReleasedReason));
            // Wer selbst ändert, bekommt keinen Hinweis (Review M-4).
            Assert.False(await db.AdminNotices.AnyAsync(n => n.Scope == CleanupRuleTransitions.NoticeScope(rule.Id), Ct));
        }
        lock (received)
            Assert.Equal((candidate.Id, CleanupCandidateState.Released), (Assert.Single(received).CandidateId, received[0].State));

        // disarm: ohne Grund, ohne Hinweis.
        var rearmed = await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/arm"));
        Assert.False(rearmed.DryRun);
        var disarmed = await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/disarm"));
        Assert.Equal((true, (string?)null), (disarmed.DryRun, disarmed.DryRunReason));
        await using (var db = await host.ContextAsync())
            Assert.False(await db.AdminNotices.AnyAsync(n => n.Scope == CleanupRuleTransitions.NoticeScope(rule.Id), Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Writes_refuse_while_a_run_holds_the_lock_and_run_enqueues_a_job(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var rule = await host.CreateRuleAsync(Valid(movies.Id));
        await using (await host.Host.Services.GetRequiredService<IJobLock>().AcquireAsync(JobLockKeys.CleanupRun, Ct))
        {
            foreach (var (method, url, body) in new (HttpMethod, string, object?)[]
            {
                (HttpMethod.Post, $"/cleanup/rules/{rule.Id}/arm", null),
                (HttpMethod.Post, $"/cleanup/rules/{rule.Id}/disarm", null),
                (HttpMethod.Put, $"/cleanup/rules/{rule.Id}", new CleanupRuleInput(GraceDays: 1, Version: rule.Version)),
                (HttpMethod.Delete, $"/cleanup/rules/{rule.Id}", null),
            })
            {
                Assert.Equal(CleanupErrors.RunInProgress, await ProblemCodeAsync(await host.SendJsonAsync(method, url, body), HttpStatusCode.Conflict));
            }
        }
        Assert.True((await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Get, $"/cleanup/rules/{rule.Id}"))).DryRun);

        // run (auch im DryRun) → 202, Job cleanup-run mit der Regel als Ziel.
        var accepted = await host.ReadAsync<JobEnqueueResult>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/run"), HttpStatusCode.Accepted);
        await using (var db = await host.ContextAsync())
        {
            var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == accepted.JobId, Ct);
            Assert.Equal((JobKinds.CleanupRun, JobTargetTypes.CleanupRule, (Guid?)rule.Id), (job.Kind, job.TargetType, job.TargetId));
            Assert.Contains("Manual", job.Parameters, StringComparison.Ordinal);
        }
        await host.WaitForIdleAsync(JobKinds.CleanupRun);

        // Angehaltener Lauf der Regel → 409 run_paused.
        await using (var db = await host.ContextAsync())
        {
            db.CleanupRuns.Add(new CleanupRun { RuleId = rule.Id, State = CleanupRunState.Paused, PausedReason = CleanupPausedReason.Limits, StartedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(Ct);
        }
        Assert.Equal(CleanupErrors.RunPaused, await ProblemCodeAsync(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/run"), HttpStatusCode.Conflict));

        // lastRun: neuester Lauf je Regel (der angehaltene nach dem manuellen), ohne Lauf null.
        var other = await host.CreateRuleAsync(Valid(movies.Id, name: "Ohne Lauf"));
        var listed = await host.ReadAsync<List<CleanupRuleView>>(await host.SendJsonAsync(HttpMethod.Get, "/cleanup/rules"));
        var last = listed.Single(r => r.Id == rule.Id).LastRun;
        Assert.Equal((CleanupRunState.Paused, CleanupPausedReason.Limits, (Guid?)rule.Id), (last?.State, last?.PausedReason, last?.RuleId));
        Assert.Null(listed.Single(r => r.Id == other.Id).LastRun);
        Assert.Equal(last, (await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Get, $"/cleanup/rules/{rule.Id}"))).LastRun);
        Assert.Equal(CleanupErrors.RuleNotFound, await ProblemCodeAsync(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{Guid.CreateVersion7()}/run"), HttpStatusCode.NotFound));

        // Löschen verwirft den angehaltenen Lauf.
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendJsonAsync(HttpMethod.Delete, $"/cleanup/rules/{rule.Id}")).StatusCode);
        await using (var db = await host.ContextAsync())
            Assert.Equal(CleanupRunState.Discarded, (await db.CleanupRuns.SingleAsync(r => r.PausedReason == CleanupPausedReason.Limits, Ct)).State);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Preview_names_waiting_users_and_keepers_and_truncates(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var films = await host.AddMoviesAsync(movies.Id, CleanupRuleService.PreviewLimit + 5, bytes: 2_000);
        var anna = await host.AddActiveUserAsync(movies.Id, "anna");
        var ben = await host.AddActiveUserAsync(movies.Id, "ben");
        // Anna hat alles gesehen, Ben nur den ersten Film: der trifft, alle anderen warten auf Ben.
        await host.WatchAsync(films.Select(f => (anna, f.Id)).Append((ben, films[0].Id)).Append((ben, films[1].Id)));
        await using (var db = await host.ContextAsync())
        {
            db.KeepMarks.Add(new KeepMark { ItemId = films[1].Id, UserId = ben, Reason = "geheim", CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(Ct);
        }

        var addedOnly = await host.CreateRuleAsync(Valid(movies.Id, "Alt"));
        var all = await host.ReadAsync<CleanupPreview>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{addedOnly.Id}/preview"));
        Assert.Equal((films.Count - 1, (films.Count - 1) * 2_000L, true), (all.Count, all.Bytes, all.Truncated));
        Assert.Equal(CleanupRuleService.PreviewLimit, all.Items.Count);
        Assert.Equal(["ben"], all.Items.Single(i => i.ItemId == films[2].Id).WaitingFor);

        // Entwurf über die gespeicherte Regel: watchedBy allUsers, nichts gespeichert.
        var draft = await host.ReadAsync<CleanupPreview>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{addedOnly.Id}/preview",
            new CleanupRuleInput(Conditions: And(WatchedByAll(), AddedOver(30)))));
        Assert.Equal((1, 2_000L, false), (draft.Count, draft.Bytes, draft.Truncated));
        var hit = draft.Items[0];
        Assert.Equal((films[0].Id, (IReadOnlyList<string>?)null), (hit.ItemId, hit.KeptBy));
        Assert.Equal([CleanupConditionFields.WatchedBy, CleanupConditionFields.AddedDaysAgo], hit.Reasons);
        Assert.Empty(hit.WaitingFor);
        // Der von Ben behaltene Film träfe sonst: KeptBy nennt Ben, nie die Notiz.
        var kept = Assert.Single(draft.Items, i => i.KeptBy is not null);
        Assert.Equal((films[1].Id, "ben"), (kept.ItemId, Assert.Single(kept.KeptBy!)));
        Assert.Equal(2, draft.Items.Count);
        var unchanged = Assert.Single((await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Get, $"/cleanup/rules/{addedOnly.Id}"))).Conditions.Children!);
        Assert.Equal(CleanupConditionFields.AddedDaysAgo, unchanged.Field);

        Assert.Equal(CleanupErrors.RuleConditionInvalid, await ProblemCodeAsync(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{addedOnly.Id}/preview",
            new CleanupRuleInput(Conditions: And(new CleanupConditionNode(Field: "nope", Op: "=")))), HttpStatusCode.BadRequest));
        Assert.Equal(CleanupErrors.RuleNotFound, await ProblemCodeAsync(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{Guid.CreateVersion7()}/preview"),
            HttpStatusCode.NotFound));
        await using (var db = await host.ContextAsync())
            Assert.False(await db.CleanupCandidates.AnyAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Templates_are_valid_inputs(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var templates = await host.ReadAsync<List<CleanupRuleTemplate>>(await host.SendJsonAsync(HttpMethod.Get, "/cleanup/rules/templates"));
        Assert.Equal([CleanupRuleTemplates.WatchedDays, CleanupRuleTemplates.NeverWatchedDays, CleanupRuleTemplates.DiskLow], templates.Select(t => t.Key));
        foreach (var template in templates)
        {
            var created = await host.CreateRuleAsync(template.Rule with { LibraryIds = [movies.Id] });
            Assert.True(created.DryRun);
            Assert.Equal(template.Rule.Action, created.Action);
        }
        var disk = templates.Single(t => t.Key == CleanupRuleTemplates.DiskLow).Rule;
        Assert.NotEqual(CleanupAction.MoveToTrash, disk.Action);
        Assert.True(CleanupConditions.UsesField(disk.Conditions!, CleanupConditionFields.DiskFreePercent));
    }
}
