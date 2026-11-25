using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Users;

namespace Snugshelf.IntegrationTests.Cleanup;

/// <summary>
/// API der Lösch-Regeln aus Welle 0b-2 auf beiden Providern: lesende Endpunkte (Regeln, Läufe mit DryRun-Treffern,
/// Kandidaten mit Filter und Cursor, Markierungen ohne fremde Notiz, Papierkorb), <c>discard</c>, 501 der Platzhalter,
/// nur Admins, <c>maxKeepMarks</c> in <c>PATCH /users/{id}</c>.
/// </summary>
public sealed class CleanupApiTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Read_endpoints_discard_and_placeholders(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movies = new List<Item>();
        for (var n = 0; n < 3; n++)
            movies.Add(await host.AddItemAsync(library.Id, ItemKind.Movie, "Film " + n));
        var user = await host.AddUserAsync();
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { library.Id } })).StatusCode);
        var rule = new CleanupRule { Name = "Alt", NameKey = User.NormalizeName("Alt"), Action = CleanupAction.MoveToTrash, Scope = CleanupScope.Movie, CreatedAt = T0, ChangedAt = T0 };
        var job = new Job { Kind = JobKinds.CleanupRun, State = JobState.WaitingForApproval, CreatedAt = T0, Parameters = "{}" };
        var paused = new CleanupRun { RuleId = rule.Id, JobId = job.Id, State = CleanupRunState.Paused, PausedReason = CleanupPausedReason.Limits, StartedAt = T0 };
        var dry = new CleanupRun { RuleId = rule.Id, DryRun = true, State = CleanupRunState.Succeeded, StartedAt = T0.AddMinutes(1), FinishedAt = T0.AddMinutes(2) };
        await using (var db = await host.ContextAsync())
        {
            db.CleanupRules.Add(rule);
            db.CleanupRuleLibraries.Add(new CleanupRuleLibrary { RuleId = rule.Id, LibraryId = library.Id });
            db.Jobs.Add(job);
            db.CleanupRuns.AddRange(paused, dry);
            db.CleanupRunItems.Add(new CleanupRunItem { RunId = dry.Id, ItemId = movies[0].Id, Title = "Film 0", Bytes = 5, Action = CleanupAction.MoveToTrash });
            foreach (var movie in movies)
            {
                var candidate = new CleanupCandidate { ItemId = movie.Id, LibraryId = library.Id, DeleteAt = T0.AddDays(7), Action = CleanupAction.MoveToTrash, CreatedAt = T0, ChangedAt = T0 };
                db.CleanupCandidates.Add(candidate);
                db.CleanupCandidateRules.Add(new CleanupCandidateRule { CandidateId = candidate.Id, RuleId = rule.Id });
            }
            db.KeepMarks.Add(new KeepMark { ItemId = movies[0].Id, UserId = user, Reason = "Lieblingsfilm", CreatedAt = T0 });
            db.KeepMarks.Add(new KeepMark { ItemId = movies[1].Id, UserId = host.AdminId, Locked = true, CreatedAt = T0 });
            await db.SaveChangesAsync(Ct);
        }

        var rules = await host.ReadAsync<List<CleanupRuleView>>(await host.SendAsync(HttpMethod.Get, "/cleanup/rules"));
        var view = Assert.Single(rules);
        Assert.Equal([library.Id], view.LibraryIds);
        Assert.True(view.DryRun);
        Assert.Equal(CleanupErrors.RuleNotFound, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Get, $"/cleanup/rules/{Guid.CreateVersion7()}")));

        var runs = await host.ReadAsync<List<CleanupRunView>>(await host.SendAsync(HttpMethod.Get, $"/cleanup/runs?ruleId={rule.Id}"));
        Assert.Equal([dry.Id, paused.Id], runs.Select(r => r.Id));
        Assert.All(runs, r => Assert.Null(r.RunItems));
        var detail = await host.ReadAsync<CleanupRunView>(await host.SendAsync(HttpMethod.Get, $"/cleanup/runs/{dry.Id}"));
        Assert.Equal("Film 0", Assert.Single(detail.RunItems!).Title);

        // Kandidaten: Seite zu zwei, Cursor, Filter, Titel.
        var first = await host.ReadAsync<CleanupCandidatePage>(await host.SendAsync(HttpMethod.Get, $"/cleanup/candidates?limit=2&ruleId={rule.Id}"));
        Assert.Equal(2, first.Items.Count);
        Assert.NotNull(first.NextCursor);
        var second = await host.ReadAsync<CleanupCandidatePage>(await host.SendAsync(HttpMethod.Get, $"/cleanup/candidates?limit=2&cursor={first.NextCursor}"));
        Assert.Null(second.NextCursor);
        Assert.Equal(movies.Select(m => m.Id).Order(), first.Items.Concat(second.Items).Select(c => c.ItemId).Order());
        Assert.All(first.Items, c => Assert.Equal([rule.Id], c.RuleIds));
        Assert.Equal("Film 1", (await host.ReadAsync<CleanupCandidatePage>(await host.SendAsync(HttpMethod.Get, $"/cleanup/candidates?itemId={movies[1].Id}"))).Items.Single().Title);
        Assert.Empty((await host.ReadAsync<CleanupCandidatePage>(await host.SendAsync(HttpMethod.Get, "/cleanup/candidates?state=deleted"))).Items);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.SendAsync(HttpMethod.Get, "/cleanup/candidates?cursor=kaputt")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.SendAsync(HttpMethod.Get, "/cleanup/candidates?state=weg")).StatusCode);
        Assert.Equal(CleanupErrors.CandidateNotFound, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Get, $"/cleanup/candidates/{Guid.CreateVersion7()}")));

        // Markierungen: eigene mit Notiz, Admin-Übersicht ohne Notiz.
        var own = Assert.Single(await host.ReadAsync<List<KeepMarkView>>(await host.SendAsync(HttpMethod.Get, "/users/me/keeps", userId: user)));
        Assert.Equal(("Film 0", "Lieblingsfilm"), (own.Title, own.Reason));
        var all = await host.ReadAsync<List<KeepMarkView>>(await host.SendAsync(HttpMethod.Get, "/cleanup/keeps"));
        Assert.Equal(2, all.Count);
        Assert.All(all, k => Assert.Null(k.Reason));
        Assert.True(Assert.Single(all, k => k.Locked).UserName == "admin");
        Assert.Empty(await host.ReadAsync<List<TrashEntryView>>(await host.SendAsync(HttpMethod.Get, "/cleanup/trash")));

        // Nur Admins.
        foreach (var url in new[] { "/cleanup/rules", "/cleanup/runs", "/cleanup/candidates", "/cleanup/keeps", "/cleanup/trash" })
            Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(HttpMethod.Get, url, userId: user)).StatusCode);

        // Platzhalter der Welle 1.
        Assert.Equal(HttpStatusCode.NotImplemented, (await host.SendAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/arm")).StatusCode);
        Assert.Equal(HttpStatusCode.NotImplemented, (await host.SendAsync(HttpMethod.Post, $"/cleanup/runs/{paused.Id}/approve")).StatusCode);
        Assert.Equal(HttpStatusCode.NotImplemented, (await host.SendAsync(HttpMethod.Post, $"/items/{movies[2].Id}/keep", new { }, userId: user)).StatusCode);
        Assert.Equal(HttpStatusCode.NotImplemented, (await host.SendAsync(HttpMethod.Delete, $"/cleanup/trash/{Guid.CreateVersion7()}")).StatusCode);

        // discard: Lauf verworfen, Job unterbrochen, Kandidaten bleiben, Event an Admins; zweites Mal 409.
        var received = new List<CleanupRunChanged>();
        using var subscription = host.Host.Services.GetRequiredService<IEventBus>().Subscribe<CleanupRunChanged>(e => received.Add(e));
        var discarded = await host.ReadAsync<CleanupRunView>(await host.SendAsync(HttpMethod.Post, $"/cleanup/runs/{paused.Id}/discard"));
        Assert.Equal(CleanupRunState.Discarded, discarded.State);
        Assert.Equal(CleanupRunState.Discarded, Assert.Single(received).State);
        await using (var db = await host.ContextAsync())
        {
            var stored = await db.Jobs.SingleAsync(j => j.Id == job.Id, Ct);
            Assert.Equal((JobState.Interrupted, CleanupErrors.RunDiscarded), (stored.State, stored.Error));
            Assert.Equal(3, await db.CleanupCandidates.CountAsync(c => c.State == CleanupCandidateState.Pending, Ct));
        }
        Assert.Equal(CleanupErrors.RunNotPaused, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Post, $"/cleanup/runs/{paused.Id}/discard")));
        Assert.Equal(CleanupErrors.RunNotFound, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Post, $"/cleanup/runs/{Guid.CreateVersion7()}/discard")));
        await using (await host.Host.Services.GetRequiredService<IJobLock>().AcquireAsync(JobLockKeys.CleanupRun, Ct))
            Assert.Equal(CleanupErrors.RunInProgress, await ItemHost.CodeAsync(await host.SendAsync(HttpMethod.Post, $"/cleanup/runs/{dry.Id}/discard")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Keep_quota_is_set_per_user_with_audit(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await host.SendAsync(HttpMethod.Patch, $"/users/{user}", new { maxKeepMarks = -1 })).StatusCode);
        var patched = await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Patch, $"/users/{user}", new { maxKeepMarks = 5 }));
        Assert.Equal(5, patched.MaxKeepMarks);
        Assert.Equal(5, (await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Get, $"/users/{user}"))).MaxKeepMarks);
        await using var db = await host.ContextAsync();
        var audit = await db.SecurityAudits.SingleAsync(a => a.Kind == SecurityAuditKind.UserRestrictionsChanged, Ct);
        Assert.Contains("maxKeepMarks", audit.Detail, StringComparison.Ordinal);
    }
}
