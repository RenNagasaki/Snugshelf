using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Api;
using Snugshelf.Cleanup.Candidates;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Metadata;
using Snugshelf.Data.Home;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;

namespace Snugshelf.IntegrationTests.Cleanup.Candidates;

/// <summary>
/// Behalten (<c>POST/DELETE /items/{id}/keep</c>, DELETION_RULES §Ausnahmen, Review M-1) und Hub „Bald gelöscht“ (M-13) auf
/// beiden Providern: Sicht, Kontingent samt Gästen, gleichzeitige Markierungen am Limit, Admin-Schutz, Altersfreigabe im Hub.
/// </summary>
public sealed class KeepAndHubTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Keeping_an_invisible_item_answers_404_and_locked_by_a_user_403(DatabaseKind kind)
    {
        await using var host = await CandidateHost.StartAsync(kind, postgres);
        var mine = await host.AddLibraryAsync("Meine");
        var other = await host.AddLibraryAsync("Fremd");
        var hidden = await host.AddItemAsync(other.Id, "Fremd");
        var visible = await host.AddItemAsync(mine.Id, "Sichtbar");
        var user = await host.AddUserAsync(libraries: mine.Id);

        var invisible = await host.SendAsync(HttpMethod.Post, $"/items/{hidden.Id}/keep", new { }, user);
        var locked = await host.SendAsync(HttpMethod.Post, $"/items/{visible.Id}/keep", new { locked = true }, user);
        var unkeepMissing = await host.SendAsync(HttpMethod.Delete, $"/items/{visible.Id}/keep", null, user);
        var past = await host.SendAsync(HttpMethod.Post, $"/items/{visible.Id}/keep", new { expiresAt = host.Now.AddMinutes(-1) }, user);

        Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), (invisible.StatusCode, await CandidateHost.CodeAsync(invisible)));
        Assert.Equal((HttpStatusCode.Forbidden, CleanupErrors.KeepAdminOnly), (locked.StatusCode, await CandidateHost.CodeAsync(locked)));
        Assert.Equal((HttpStatusCode.NotFound, CleanupErrors.KeepNotFound), (unkeepMissing.StatusCode, await CandidateHost.CodeAsync(unkeepMissing)));
        Assert.Equal(HttpStatusCode.BadRequest, past.StatusCode);
        await using var db = await host.ContextAsync();
        Assert.Empty(await db.KeepMarks.ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_guest_keeps_twenty_items_the_21st_is_refused_and_expired_marks_and_updates_do_not_count(DatabaseKind kind)
    {
        await using var host = await CandidateHost.StartAsync(kind, postgres);
        var library = await host.AddLibraryAsync();
        var guest = await host.AddUserAsync(maxKeepMarks: UserDefaults.GuestMaxKeepMarks, libraries: library.Id);
        var items = new List<Item>();
        for (var i = 0; i < 22; i++)
            items.Add(await host.AddItemAsync(library.Id, "Film " + i));
        await using (var db = await host.ContextAsync())
        {
            await db.Users.Where(u => u.Id == guest).ExecuteUpdateAsync(u => u.SetProperty(x => x.IsGuest, true), Ct);
            // Eine abgelaufene Markierung zählt nicht zum Kontingent.
            db.KeepMarks.Add(new KeepMark { ItemId = items[21].Id, UserId = guest, ExpiresAt = host.Now.AddDays(-1), CreatedAt = host.Now.AddDays(-5) });
            await db.SaveChangesAsync(Ct);
        }

        for (var i = 0; i < 20; i++)
            Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Post, $"/items/{items[i].Id}/keep", new { }, guest)).StatusCode);
        var refused = await host.SendAsync(HttpMethod.Post, $"/items/{items[20].Id}/keep", new { }, guest);
        var update = await host.SendAsync(HttpMethod.Post, $"/items/{items[0].Id}/keep", new { reason = "neu" }, guest);
        var reactivate = await host.SendAsync(HttpMethod.Post, $"/items/{items[21].Id}/keep", new { }, guest);

        Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.KeepQuotaExceeded), (refused.StatusCode, await CandidateHost.CodeAsync(refused)));
        Assert.Equal("neu", (await host.ReadAsync<KeepMarkView>(update)).Reason);
        Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.KeepQuotaExceeded), (reactivate.StatusCode, await CandidateHost.CodeAsync(reactivate)));
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/items/{items[0].Id}/keep", null, guest)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Post, $"/items/{items[20].Id}/keep", new { }, guest)).StatusCode);
        await using var check = await host.ContextAsync();
        Assert.Equal(21, await check.KeepMarks.CountAsync(m => m.UserId == guest, Ct));
        Assert.Equal(21, await check.CleanupAuditEntries.CountAsync(a => a.ActorId == guest && a.Action == CleanupAuditAction.KeepAdded, Ct));
        Assert.Equal(1, await check.CleanupAuditEntries.CountAsync(a => a.ActorId == guest && a.Action == CleanupAuditAction.KeepRemoved, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_parallel_marks_at_the_limit_create_exactly_one(DatabaseKind kind)
    {
        await using var host = await CandidateHost.StartAsync(kind, postgres);
        var library = await host.AddLibraryAsync();
        var user = await host.AddUserAsync(maxKeepMarks: 1, libraries: library.Id);
        var a = await host.AddItemAsync(library.Id, "A");
        var b = await host.AddItemAsync(library.Id, "B");

        var responses = await Task.WhenAll(
            host.SendAsync(HttpMethod.Post, $"/items/{a.Id}/keep", new { }, user),
            host.SendAsync(HttpMethod.Post, $"/items/{b.Id}/keep", new { }, user));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        await using var db = await host.ContextAsync();
        Assert.Equal(1, await db.KeepMarks.CountAsync(m => m.UserId == user, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_second_admin_lock_keeps_exactly_one_locked_mark_which_only_admins_remove(DatabaseKind kind)
    {
        await using var host = await CandidateHost.StartAsync(kind, postgres);
        var library = await host.AddLibraryAsync();
        var item = await host.AddItemAsync(library.Id, "A");
        var second = await host.AddUserAsync(UserRole.Admin);
        var user = await host.AddUserAsync(libraries: library.Id);

        var first = await host.ReadAsync<KeepMarkView>(await host.SendAsync(HttpMethod.Post, $"/items/{item.Id}/keep", new { locked = true, reason = "Archiv" }));
        var again = await host.SendAsync(HttpMethod.Post, $"/items/{item.Id}/keep", new { locked = true, reason = "Anders" }, second);
        var byUser = await host.SendAsync(HttpMethod.Delete, $"/items/{item.Id}/keep?locked=true", null, user);

        var view = await host.ReadAsync<KeepMarkView>(again);
        Assert.Equal((first.Id, true, host.AdminId), (view.Id, view.Locked, view.UserId));
        Assert.Equal((HttpStatusCode.Forbidden, CleanupErrors.KeepAdminOnly), (byUser.StatusCode, await CandidateHost.CodeAsync(byUser)));
        await using (var db = await host.ContextAsync())
        {
            var mark = await db.KeepMarks.AsNoTracking().SingleAsync(m => m.ItemId == item.Id, Ct);
            Assert.Equal((true, "Archiv"), (mark.Locked, mark.Reason));
        }
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/items/{item.Id}/keep?locked=true", null, second)).StatusCode);
        await using var check = await host.ContextAsync();
        Assert.Empty(await check.KeepMarks.ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_badge_names_the_expiry_of_only_the_callers_own_unexpired_mark(DatabaseKind kind)
    {
        await using var host = await CandidateHost.StartAsync(kind, postgres);
        var library = await host.AddLibraryAsync();
        var timed = await host.AddItemAsync(library.Id, "Befristet");
        var openEnded = await host.AddItemAsync(library.Id, "Ohne Ende");
        var foreign = await host.AddItemAsync(library.Id, "Fremd");
        var user = await host.AddUserAsync(libraries: library.Id);
        var other = await host.AddUserAsync(libraries: library.Id);
        var until = host.Now.AddDays(10);
        var lockedUntil = host.Now.AddDays(30);

        var mark = await host.ReadAsync<KeepMarkView>(await host.SendAsync(HttpMethod.Post, $"/items/{timed.Id}/keep", new { expiresAt = until }, user));
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Post, $"/items/{openEnded.Id}/keep", new { }, user)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Post, $"/items/{foreign.Id}/keep", new { expiresAt = until }, other)).StatusCode);
        // Admin locks keep a badge on the item after the own mark expired; their expiry must never show up as the caller's.
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Post, $"/items/{timed.Id}/keep", new { locked = true, expiresAt = lockedUntil })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Post, $"/items/{foreign.Id}/keep", new { locked = true, expiresAt = lockedUntil })).StatusCode);
        async Task<CleanupBadge?> BadgeAsync(Item item) =>
            (await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Get, $"/items/{item.Id}", userId: user))).Cleanup;

        await using (var db = await host.ContextAsync())
            Assert.Equal(until, (await db.KeepMarks.AsNoTracking().SingleAsync(m => m.Id == mark.Id, Ct)).ExpiresAt);
        var timedBadge = await BadgeAsync(timed);
        var openBadge = await BadgeAsync(openEnded);
        var foreignBadge = await BadgeAsync(foreign);
        Assert.Equal((true, (DateTimeOffset?)until), (timedBadge!.KeptByMe, timedBadge.KeptByMeUntil));
        Assert.Equal((true, (DateTimeOffset?)null), (openBadge!.KeptByMe, openBadge.KeptByMeUntil));
        Assert.Equal((false, (DateTimeOffset?)null, true), (foreignBadge!.KeptByMe, foreignBadge.KeptByMeUntil, foreignBadge.Locked));

        host.Clock.Advance(TimeSpan.FromDays(11));

        var expiredBadge = await BadgeAsync(timed);
        var stillOpenBadge = await BadgeAsync(openEnded);
        Assert.Equal((false, (DateTimeOffset?)null, true), (expiredBadge!.KeptByMe, expiredBadge.KeptByMeUntil, expiredBadge.Locked));
        Assert.Equal((true, (DateTimeOffset?)null), (stillOpenBadge!.KeptByMe, stillOpenBadge.KeptByMeUntil));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Keeping_an_episode_keeps_the_pending_candidate_of_its_show(DatabaseKind kind)
    {
        await using var host = await CandidateHost.StartAsync(kind, postgres);
        var library = await host.AddLibraryAsync();
        var show = await host.AddItemAsync(library.Id, "Serie", VideoKinds.Show);
        var season = await host.AddItemAsync(library.Id, "Staffel 1", VideoKinds.Season, show.Id);
        var episode = await host.AddItemAsync(library.Id, "Folge 1", VideoKinds.Episode, season.Id);
        var rule = await host.AddRuleAsync(library.Id, "Serien", configure: r => r.Scope = CleanupScope.Show);
        host.Matcher.Hit(rule.Id, library.Id, show.Id);
        await host.RunRuleAsync(rule.Id);

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Post, $"/items/{episode.Id}/keep", new { })).StatusCode);

        var candidate = await host.CandidateAsync(show.Id);
        Assert.Equal(CleanupCandidateState.Kept, candidate.State);
        // D113: die Markierung ein KeepAdded am Item, der Übergang des Kandidaten ein Kept, nicht zwei Kept.
        await using var check = await host.ContextAsync();
        var audit = await check.CleanupAuditEntries.AsNoTracking().Where(a => a.Action == CleanupAuditAction.Kept || a.Action == CleanupAuditAction.KeepAdded)
            .Select(a => new { a.Action, a.ItemId, a.CandidateId, a.ActorId }).ToListAsync(Ct);
        Assert.Equal(2, audit.Count);
        Assert.Contains(new { Action = CleanupAuditAction.KeepAdded, ItemId = (Guid?)episode.Id, CandidateId = (Guid?)null, ActorId = (Guid?)host.AdminId }, audit);
        Assert.Contains(new { Action = CleanupAuditAction.Kept, ItemId = (Guid?)show.Id, CandidateId = (Guid?)candidate.Id, ActorId = (Guid?)host.AdminId }, audit);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_soon_deleted_hub_lists_only_visible_deleting_candidates_in_date_order(DatabaseKind kind)
    {
        await using var host = await CandidateHost.StartAsync(kind, postgres);
        var library = await host.AddLibraryAsync();
        var other = await host.AddLibraryAsync("Fremd");
        var late = await host.AddItemAsync(library.Id, "Spät", ageRating: 6);
        var soon = await host.AddItemAsync(library.Id, "Bald", ageRating: 12);
        var adult = await host.AddItemAsync(library.Id, "FSK 18", ageRating: 18);
        var notify = await host.AddItemAsync(library.Id, "Nur Hinweis", ageRating: 0);
        var kept = await host.AddItemAsync(library.Id, "Behalten", ageRating: 0);
        var foreign = await host.AddItemAsync(other.Id, "Fremd", ageRating: 0);
        await using (var db = await host.ContextAsync())
        {
            void Add(Item item, int days, CleanupAction action = CleanupAction.DeleteFiles, CleanupCandidateState state = CleanupCandidateState.Pending) =>
                db.CleanupCandidates.Add(new CleanupCandidate
                {
                    ItemId = item.Id, LibraryId = item.LibraryId, DeleteAt = host.Now.AddDays(days), Action = action, State = state, CreatedAt = host.Now, ChangedAt = host.Now,
                });
            Add(late, 9);
            Add(soon, 2);
            Add(adult, 1);
            Add(notify, 1, CleanupAction.NotifyOnly);
            Add(kept, 1, state: CleanupCandidateState.Kept);
            Add(foreign, 1);
            await db.SaveChangesAsync(Ct);
        }
        var hub = host.Service<IEnumerable<IHomeHub>>().OfType<SoonDeletedHub>().Single();
        var child = new ItemViewer(Guid.CreateVersion7(), false, new HashSet<Guid> { library.Id }, 12, UnratedPolicy.Hide);

        IReadOnlyList<HomeHubResult> childHub, adminHub;
        await using (var db = await host.ContextAsync())
        {
            childHub = await hub.GetAsync(db, child, new HomeContext(host.Now, 10), Ct);
            adminHub = await hub.GetAsync(db, ItemViewer.Admin(host.AdminId), new HomeContext(host.Now, 2), Ct);
        }

        var result = Assert.Single(childHub);
        Assert.Equal((CleanupHubs.SoonDeleted, (Guid?)null), (result.Key, result.LibraryId));
        Assert.Equal([soon.Id, late.Id], result.ItemIds);
        // Admins sehen alles; Gleichstand beim Datum nach Id, Grenze des Aufrufs.
        Assert.Equal(new[] { adult.Id, foreign.Id }.Order(), Assert.Single(adminHub).ItemIds);
        Assert.Equal(25, hub.Order);
    }
}
