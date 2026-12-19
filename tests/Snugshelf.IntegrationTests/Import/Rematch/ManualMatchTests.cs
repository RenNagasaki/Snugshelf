using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Import;
using Snugshelf.Import.Rematch;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Import.Runs;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Import.Rematch;

/// <summary>Manuelle Zuordnung (IMPORT „Matching“ › „Manuelle Zuordnung“, „Tests“, D49), beide Provider.</summary>
public sealed class ManualMatchTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset T0 = RunHarness.T0;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Ein Lauf mit ungematchtem Quell-Item <c>m1</c> (tmdb 999, zwei Plays, gesehen) und User des Accounts <c>a</c>.</summary>
    private static async Task<(ImportHarness H, Guid User, ImportSourceItem Row)> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        var user = await h.AddAccountAsync("a");
        h.Fake.Items.Add(RunHarness.Movie("m1", "999"));
        h.SetStates("a", RunHarness.State("m1", 2, [1, 2], watched: true, watchedAt: T0.AddDays(5)));
        await h.RunAsync();
        return (h, user, await h.SourceItemAsync("m1"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Confirmed_match_moves_events_and_state_and_the_next_run_changes_nothing(DatabaseKind kind)
    {
        var (h, user, row) = await StartAsync(kind, postgres);
        await using var _ = h;
        var movie = await h.AddMovieAsync("Other title", null, "x.mkv");

        var job = await h.Host.WaitForJobAsync(await h.PutMatchAsync(row.Id, movie.Id));

        Assert.Equal(1, job.Result()[RematchResults.AssignmentsApplied]);
        var stored = await h.SourceItemAsync("m1");
        Assert.Equal((ImportMatchStatus.Matched, movie.Id, ImportMatchedBy.Manual), (stored.Status, stored.ItemId, stored.MatchedBy));
        Assert.All(await h.EventsAsync(user), e => Assert.Equal(movie.Id, e.ItemId));
        var state = await h.StateAsync(user, movie.Id);
        Assert.Equal((2, true), (state!.PlayCount, state.Watched));

        var (_, run) = await h.RunAsync();
        Assert.Equal(0, run!.Report!.Users.Single().Imported);
        Assert.Equal(movie.Id, (await h.SourceItemAsync("m1")).ItemId);
        Assert.Equal(state.Version, (await h.StateAsync(user, movie.Id))!.Version);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deliberately_without_match_stays_parked_and_release_rematches_an_archived_source(DatabaseKind kind)
    {
        var (h, user, row) = await StartAsync(kind, postgres);
        await using var _ = h;
        var movie = await h.AddMovieAsync("Matrix", "999", "matrix.mkv");

        await h.Host.WaitForJobAsync(await h.PutMatchAsync(row.Id, null));
        var stored = await h.SourceItemAsync("m1");
        Assert.Equal((ImportMatchStatus.Unmatched, ImportMatchedBy.Manual, (Guid?)null), (stored.Status, stored.MatchedBy, stored.ItemId));

        // Weder Lauf noch Neuabgleich ordnen es zu, obwohl jetzt ein Item mit tmdb 999 da ist.
        await h.RunAsync();
        await h.IdentityChangedAsync(h.LibraryId, movie.Id);
        Assert.Null((await h.SourceItemAsync("m1")).ItemId);
        Assert.All(await h.EventsAsync(user), e => Assert.Null(e.ItemId));

        // Lösen bei archivierter Quelle: lokaler Neuabgleich ordnet automatisch zu.
        await using (var db = await h.Host.ContextAsync())
            await db.ImportSources.Where(s => s.Id == h.SourceId).ExecuteUpdateAsync(u => u.SetProperty(s => s.ArchivedAt, T0), Ct);
        h.Fake.Reachable = false;
        var released = await h.Host.ReadAsync<RunHarness.JobAcceptedView>(
            await h.Host.SendAsync(HttpMethod.Delete, $"/import/sources/{h.SourceId}/items/{row.Id}/match"), HttpStatusCode.Accepted);
        await h.Host.WaitForJobAsync(released.JobId);
        stored = await h.SourceItemAsync("m1");
        Assert.Equal((ImportMatchStatus.Matched, ImportMatchedBy.Auto, movie.Id), (stored.Status, stored.MatchedBy, stored.ItemId));
        Assert.Equal(2, (await h.StateAsync(user, movie.Id))!.PlayCount);

        // Jetzt automatisch: DELETE → 409.
        Assert.Equal(ImportErrors.MatchNotManual, await ItemHost.CodeAsync(
            await h.Host.SendAsync(HttpMethod.Delete, $"/import/sources/{h.SourceId}/items/{row.Id}/match")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Synchronous_checks_reject_without_a_job(DatabaseKind kind)
    {
        var (h, _, row) = await StartAsync(kind, postgres);
        await using var __ = h;
        var show = await h.Host.AddItemAsync(h.LibraryId, VideoKinds.Show, "A show");
        var removed = await h.Host.AddItemAsync(h.LibraryId, VideoKinds.Movie, "Gone", removedAt: T0);
        var otherLibrary = await h.Host.CreateLibraryAsync("Other", ItemHost.Movies, h.Host.Folder("other"));
        var outside = await h.Host.AddItemAsync(otherLibrary.Id, VideoKinds.Movie, "Outside");
        var other = await h.AddFakeSourceAsync("other");

        async Task<(HttpStatusCode, string?)> Put(Guid source, Guid sourceItem, Guid? item)
        {
            var response = await h.Host.SendAsync(HttpMethod.Put, $"/import/sources/{source}/items/{sourceItem}/match", new { itemId = item });
            return (response.StatusCode, await ItemHost.CodeAsync(response));
        }

        Assert.Equal((HttpStatusCode.BadRequest, ImportErrors.KindMismatch), await Put(h.SourceId, row.Id, show.Id));
        Assert.Equal((HttpStatusCode.Conflict, ImportErrors.ItemNotEligible), await Put(h.SourceId, row.Id, removed.Id));
        Assert.Equal((HttpStatusCode.Conflict, ImportErrors.ItemNotEligible), await Put(h.SourceId, row.Id, outside.Id));
        Assert.Equal((HttpStatusCode.BadRequest, ImportErrors.ItemNotFound), await Put(h.SourceId, row.Id, Guid.CreateVersion7()));
        Assert.Equal((HttpStatusCode.NotFound, ImportErrors.SourceItemNotFound), await Put(other, row.Id, null));
        Assert.Equal(HttpStatusCode.NotFound, (await h.Host.SendAsync(HttpMethod.Delete, $"/import/sources/{other}/items/{row.Id}/match")).StatusCode);
        await using var db = await h.Host.ContextAsync();
        Assert.False(await db.Jobs.AnyAsync(j => j.Kind == JobKinds.ImportRematch, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Job_waits_for_the_lock_and_checks_again(DatabaseKind kind)
    {
        var (h, user, row) = await StartAsync(kind, postgres);
        await using var _ = h;
        var movie = await h.AddMovieAsync("Matrix", null, "matrix.mkv");
        var locks = h.Host.Host.Services.GetRequiredService<IJobLock>();
        var held = await locks.AcquireAsync(JobLockKeys.ImportSource(h.SourceId), Ct);

        var jobId = await h.PutMatchAsync(row.Id, movie.Id);
        await using (var db = await h.Host.ContextAsync())
            await db.Items.Where(i => i.Id == movie.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.RemovedAt, T0), Ct);
        await held.DisposeAsync();

        var job = await h.Host.WaitForJobAsync(jobId, JobState.Failed);
        Assert.Equal(ImportErrors.AssignmentsSkipped, job.Error);
        Assert.Equal(1, job.Result()[RematchResults.SkippedBecause(ImportErrors.ItemNotEligible)]);
        var stored = await h.SourceItemAsync("m1");
        Assert.Equal((ImportMatchStatus.Unmatched, ImportMatchedBy.Auto), (stored.Status, stored.MatchedBy));
        Assert.All(await h.EventsAsync(user), e => Assert.Null(e.ItemId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Batch_is_all_or_nothing_synchronously_and_per_entry_in_the_job(DatabaseKind kind)
    {
        var (h, _, row) = await StartAsync(kind, postgres);
        await using var __ = h;
        var rows = new List<Guid> { row.Id };
        var movies = new List<Guid>();
        await using (var db = await h.Host.ContextAsync())
        {
            for (var i = 0; i < 3; i++)
            {
                var source = h.SourceItem("b" + i, null);
                db.ImportSourceItems.Add(source);
                rows.Add(source.Id);
            }
            await db.SaveChangesAsync(Ct);
        }
        for (var i = 0; i < 4; i++)
            movies.Add((await h.AddMovieAsync("M" + i, null, $"m{i}.mkv")).Id);
        var url = $"/import/sources/{h.SourceId}/items/match";

        // Synchron: zu viele, doppelt, ein ungültiger Eintrag → 400, nichts eingestellt.
        var tooMany = Enumerable.Range(0, ImportMatchService.MaxBatch + 1).Select(_ => new { sourceItemId = Guid.CreateVersion7(), itemId = (Guid?)null });
        Assert.Equal(ImportErrors.BatchTooLarge, await ItemHost.CodeAsync(await h.Host.SendAsync(HttpMethod.Post, url, new { items = tooMany })));
        Assert.Equal(ImportErrors.BatchDuplicate, await ItemHost.CodeAsync(await h.Host.SendAsync(HttpMethod.Post, url,
            new { items = new[] { new { sourceItemId = row.Id, itemId = (Guid?)null }, new { sourceItemId = row.Id, itemId = (Guid?)null } } })));
        var invalid = await h.Host.SendAsync(HttpMethod.Post, url, new
        {
            items = new[] { new { sourceItemId = rows[0], itemId = (Guid?)movies[0] }, new { sourceItemId = rows[1], itemId = (Guid?)Guid.CreateVersion7() } },
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using (var problem = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync(Ct)))
        {
            Assert.Equal(ImportErrors.BatchInvalid, problem.RootElement.GetProperty("code").GetString());
            var error = Assert.Single(problem.RootElement.GetProperty("errors").EnumerateArray());
            Assert.Equal(ImportErrors.ItemNotFound, error.GetProperty("code").GetString());
        }
        await using (var db = await h.Host.ContextAsync())
            Assert.False(await db.Jobs.AnyAsync(j => j.Kind == JobKinds.ImportRematch, Ct));

        // Im Job: ein inzwischen entferntes Item → übersprungen, die übrigen angewandt, Job Failed.
        var locks = h.Host.Host.Services.GetRequiredService<IJobLock>();
        var held = await locks.AcquireAsync(JobLockKeys.ImportSource(h.SourceId), Ct);
        var accepted = await h.Host.ReadAsync<RunHarness.JobAcceptedView>(await h.Host.SendAsync(HttpMethod.Post, url,
            new { items = rows.Select((r, i) => new { sourceItemId = r, itemId = (Guid?)movies[i] }) }), HttpStatusCode.Accepted);
        await using (var db = await h.Host.ContextAsync())
            await db.Items.Where(i => i.Id == movies[3]).ExecuteUpdateAsync(u => u.SetProperty(i => i.RemovedAt, T0), Ct);
        await held.DisposeAsync();
        var job = await h.Host.WaitForJobAsync(accepted.JobId, JobState.Failed);
        Assert.Equal((3, 1), (job.Result()[RematchResults.AssignmentsApplied], job.Result()[RematchResults.AssignmentsSkipped]));
        await using var check = await h.Host.ContextAsync();
        var manual = await check.ImportSourceItems.Where(s => s.MatchedBy == ImportMatchedBy.Manual).Select(s => s.Id).ToListAsync(Ct);
        Assert.Equal(rows.Take(3).Order(), manual.Order());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task List_filters_pages_suggests_and_shows_a_changed_source(DatabaseKind kind)
    {
        var (h, _, row) = await StartAsync(kind, postgres);
        await using var _ = h;
        var suggested = await h.AddMovieAsync("FILM M1", null, "f.mkv");
        await using (var db = await h.Host.ContextAsync())
        {
            for (var i = 0; i < 3; i++)
                db.ImportSourceItems.Add(h.SourceItem("p" + i, null));
            await db.SaveChangesAsync(Ct);
        }

        var first = await h.Host.ReadAsync<Page>(await h.Host.SendAsync(HttpMethod.Get, $"/import/sources/{h.SourceId}/items?status=Unmatched&limit=2"));
        Assert.Equal(2, first.Items.Count);
        Assert.NotNull(first.Next);
        var second = await h.Host.ReadAsync<Page>(await h.Host.SendAsync(HttpMethod.Get, $"/import/sources/{h.SourceId}/items?status=Unmatched&limit=2&cursor={first.Next}"));
        Assert.Equal(2, second.Items.Count);
        Assert.Null(second.Next);
        var m1 = first.Items.Concat(second.Items).Single(i => i.Id == row.Id);
        Assert.Equal([suggested.Id], m1.Suggestions);
        Assert.False(m1.SourceChanged);
        Assert.Equal(BadRequestCode, await ItemHost.CodeAsync(
            await h.Host.SendAsync(HttpMethod.Get, $"/import/sources/{h.SourceId}/items?cursor=kaputt")));

        // Manuell zugeordnet, danach ändert ein Lauf das Abbild: Zuordnung bleibt, Liste zeigt „Quelle geändert“.
        await h.Host.WaitForJobAsync(await h.PutMatchAsync(row.Id, suggested.Id));
        h.Fake.Items[0] = RunHarness.Movie("m1", "1000");
        await h.RunAsync();
        var manual = await h.Host.ReadAsync<Page>(await h.Host.SendAsync(HttpMethod.Get, $"/import/sources/{h.SourceId}/items?matchedBy=Manual"));
        var view = Assert.Single(manual.Items);
        Assert.True(view.SourceChanged);
        Assert.Equal(suggested.Id, view.ItemId);
    }

    private const string BadRequestCode = "request.invalid";

    private sealed record ItemView(Guid Id, Guid? ItemId, bool SourceChanged, List<Guid> Suggestions);

    private sealed record Page(List<ItemView> Items, string? Next);
}
