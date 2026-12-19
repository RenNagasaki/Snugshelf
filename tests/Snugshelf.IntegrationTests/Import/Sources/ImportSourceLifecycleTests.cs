using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Paths;
using Snugshelf.Core.Security;
using Snugshelf.Import;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Import.Sources;

/// <summary>
/// Quellen anlegen, ändern, archivieren, reaktivieren (IMPORT „Instanz-Schlüssel“ und „Quelle entfernen“, D44, D46,
/// Plan <c>m35-sources</c>) auf beiden Providern gegen die Fake-Quelle.
/// </summary>
public sealed class ImportSourceLifecycleTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string NewUrl = "http://new-server.invalid:32400/";

    private static object Create(string type = FakeWatchHistorySource.Type, string url = NewUrl, string? schedule = null, int? maxImportAgeHours = null) =>
        new { type, name = "New", url, token = "very-secret-token", schedule, maxImportAgeHours };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Create_tests_the_source_and_never_returns_the_token(DatabaseKind kind)
    {
        await using var h = await SourcesHarness.StartSourcesAsync(kind, postgres);
        h.Fake.InstanceKeys[new Uri(NewUrl)] = "new-instance";
        h.Fake.Platform = SourcePlatform.Windows;

        var response = await h.Host.SendAsync(HttpMethod.Post, "/import/sources", Create(schedule: "0 3 * * *"));
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, body);
        Assert.DoesNotContain("very-secret-token", body, StringComparison.Ordinal);
        var created = await h.Host.ReadAsync<ImportSourceView>(response, HttpStatusCode.Created);
        Assert.True(created.HasToken);
        Assert.Equal("new-instance", created.SourceInstanceKey);
        Assert.Equal(SourcePlatform.Windows, created.Platform);
        Assert.Equal("0 3 * * *", created.Schedule);
        Assert.Empty(created.Libraries);
        Assert.Equal(new Uri(NewUrl), h.Fake.Connections[^1].Url);
        Assert.Equal("very-secret-token", h.Fake.Connections[^1].Token);

        foreach (var url in new[] { "/import/sources", $"/import/sources/{created.Id}" })
        {
            var read = await (await h.Host.SendAsync(HttpMethod.Get, url)).Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain("very-secret-token", read, StringComparison.Ordinal);
            Assert.DoesNotContain("fake-token", read, StringComparison.Ordinal);
        }
        await using var db = await h.Host.ContextAsync();
        Assert.DoesNotContain("very-secret-token", (await db.ImportSources.SingleAsync(s => s.Id == created.Id, Ct)).ConfigEncrypted!, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Create_is_refused_for_unreachable_denied_unknown_or_invalid_input(DatabaseKind kind)
    {
        await using var h = await SourcesHarness.StartSourcesAsync(kind, postgres);

        h.Fake.Reachable = false;
        await ExpectAsync(h, HttpMethod.Post, "/import/sources", Create(), HttpStatusCode.BadRequest, ImportErrors.SourceUnreachable);
        h.Fake.Reachable = true;
        await ExpectAsync(h, HttpMethod.Post, "/import/sources", Create(type: DeniedWatchHistorySource.Type), HttpStatusCode.BadRequest, ImportErrors.SourceUnauthorized);
        await ExpectAsync(h, HttpMethod.Post, "/import/sources", Create(type: "nope"), HttpStatusCode.BadRequest, ImportErrors.SourceTypeUnknown);
        await ExpectAsync(h, HttpMethod.Post, "/import/sources", Create(schedule: "every night"), HttpStatusCode.BadRequest, ImportErrors.ScheduleInvalid);
        await ExpectAsync(h, HttpMethod.Post, "/import/sources", Create(maxImportAgeHours: 0), HttpStatusCode.BadRequest, "request.invalid");
        await ExpectAsync(h, HttpMethod.Post, "/import/sources", Create(maxImportAgeHours: 721), HttpStatusCode.BadRequest, "request.invalid");
        // Die Instanz der Quelle aus dem Gerüst ist schon da (D46).
        await ExpectAsync(h, HttpMethod.Post, "/import/sources", Create(url: "http://other-url.invalid/"), HttpStatusCode.Conflict, ImportErrors.SourceExists);
        await ExpectAsync(h, HttpMethod.Put, $"/import/sources/{h.SourceId}", new { schedule = "nope" }, HttpStatusCode.BadRequest, ImportErrors.ScheduleInvalid);
        await ExpectAsync(h, HttpMethod.Put, $"/import/sources/{h.SourceId}", new { maxImportAgeHours = 0 }, HttpStatusCode.BadRequest, "request.invalid");

        await using var db = await h.Host.ContextAsync();
        Assert.Equal(1, await db.ImportSources.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Put_and_test_compare_the_instance_key(DatabaseKind kind)
    {
        await using var h = await SourcesHarness.StartSourcesAsync(kind, postgres);
        var other = await h.AddFakeSourceAsync("other-instance");
        h.Fake.InstanceKeys[new Uri("http://moved.invalid/")] = "moved-instance";
        h.Fake.InstanceKeys[new Uri("http://other.invalid/")] = "other-instance";

        await ExpectAsync(h, HttpMethod.Put, $"/import/sources/{h.SourceId}", new { url = "http://moved.invalid/" }, HttpStatusCode.Conflict, ImportErrors.SourceInstanceMismatch);
        await ExpectAsync(h, HttpMethod.Put, $"/import/sources/{h.SourceId}", new { url = "http://other.invalid/", acceptNewInstance = true }, HttpStatusCode.Conflict, ImportErrors.SourceExists);
        var test = await h.Host.ReadAsync<ImportSourceTestView>(await h.Host.SendAsync(HttpMethod.Post, $"/import/sources/{h.SourceId}/test"));
        Assert.True(test.InstanceMatches);
        Assert.Equal("1", Assert.Single(test.Libraries).Key);
        Assert.Equal(h.LibraryId, test.Libraries[0].MappedLibraryId);

        var moved = await h.Host.ReadAsync<ImportSourceView>(await h.Host.SendAsync(HttpMethod.Put, $"/import/sources/{h.SourceId}",
            new { url = "http://moved.invalid/", acceptNewInstance = true }));
        Assert.Equal("moved-instance", moved.SourceInstanceKey);
        Assert.Equal("http://moved.invalid/", moved.Url);
        Assert.True(moved.HasToken);
        Assert.Equal("fake-token", h.Fake.Connections[^1].Token);

        // Der Server hinter der URL wurde getauscht: Test meldet es, ohne zu speichern.
        h.Fake.InstanceKeys[new Uri("http://moved.invalid/")] = "swapped";
        test = await h.Host.ReadAsync<ImportSourceTestView>(await h.Host.SendAsync(HttpMethod.Post, $"/import/sources/{h.SourceId}/test"));
        Assert.False(test.InstanceMatches);
        await using var db = await h.Host.ContextAsync();
        Assert.Equal("moved-instance", (await db.ImportSources.SingleAsync(s => s.Id == h.SourceId, Ct)).SourceInstanceKey);
        Assert.Equal("other-instance", (await db.ImportSources.SingleAsync(s => s.Id == other, Ct)).SourceInstanceKey);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Libraries_and_path_mappings_are_replaced_and_a_source_library_maps_once(DatabaseKind kind)
    {
        await using var h = await SourcesHarness.StartSourcesAsync(kind, postgres);
        var second = await h.Host.CreateLibraryAsync("More", ItemHost.Movies, h.Host.Folder("more"));

        await ExpectAsync(h, HttpMethod.Put, $"/import/sources/{h.SourceId}",
            new { libraries = new[] { new { sourceLibraryKey = "1", libraryId = h.LibraryId }, new { sourceLibraryKey = "1", libraryId = second.Id } } },
            HttpStatusCode.Conflict, ImportErrors.SourceLibraryMapped);
        await ExpectAsync(h, HttpMethod.Put, $"/import/sources/{h.SourceId}",
            new { libraries = new[] { new { sourceLibraryKey = "1", libraryId = Guid.NewGuid() } } }, HttpStatusCode.BadRequest, "request.invalid");

        var view = await h.Host.ReadAsync<ImportSourceView>(await h.Host.SendAsync(HttpMethod.Put, $"/import/sources/{h.SourceId}", new
        {
            libraries = new[] { new { sourceLibraryKey = "1", libraryId = second.Id }, new { sourceLibraryKey = "2", libraryId = h.LibraryId } },
            pathMappings = new[] { new PathMapping("D:\\Filme", "/media/movies") },
        }));
        Assert.Equal([new ImportSourceLibraryView("1", second.Id), new ImportSourceLibraryView("2", h.LibraryId)], view.Libraries);
        Assert.Equal(new PathMapping("D:\\Filme", "/media/movies"), Assert.Single(view.PathMappings));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Archive_keeps_history_and_mappings_and_only_takes_mappings_and_libraries(DatabaseKind kind)
    {
        await using var h = await SourcesHarness.StartSourcesAsync(kind, postgres);
        var userId = await h.AddUserAsync("anna", h.LibraryId);
        var movie = await h.Host.AddItemAsync(h.LibraryId, VideoKinds.Movie, "Movie");
        await h.AddImportedAsync(userId, movie.Id, "m1", events: 2, offset: 3);
        await RebuildAsync(h, movie.Id);

        var response = await h.Host.SendAsync(HttpMethod.Delete, $"/import/sources/{h.SourceId}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        await using (var db = await h.Host.ContextAsync())
        {
            var source = await db.ImportSources.SingleAsync(s => s.Id == h.SourceId, Ct);
            Assert.NotNull(source.ArchivedAt);
            Assert.Null(source.ConfigEncrypted);
            Assert.Null(source.Schedule);
            Assert.False(source.ParallelMode);
            Assert.Equal(5, (await db.UserItemStates.SingleAsync(s => s.ItemId == movie.Id, Ct)).PlayCount);
            Assert.Equal(1, await db.ImportSourceItems.CountAsync(Ct));
            Assert.Single(await db.ImportSourceLibraries.Where(l => l.ImportSourceId == h.SourceId).ToListAsync(Ct));
            Assert.Equal(1, await db.SecurityAudits.CountAsync(a => a.Kind == SecurityAuditKind.ImportSourceArchived && a.ActorId == h.Host.AdminId, Ct));
        }

        var view = await h.Host.ReadAsync<ImportSourceView>(await h.Host.SendAsync(HttpMethod.Get, $"/import/sources/{h.SourceId}"));
        Assert.Null(view.Url);
        Assert.False(view.HasToken);
        await ExpectAsync(h, HttpMethod.Put, $"/import/sources/{h.SourceId}", new { name = "Renamed" }, HttpStatusCode.BadRequest, ImportErrors.SourceArchivedReadonly);
        await ExpectAsync(h, HttpMethod.Put, $"/import/sources/{h.SourceId}", new { url = NewUrl }, HttpStatusCode.BadRequest, ImportErrors.SourceArchivedReadonly);
        view = await h.Host.ReadAsync<ImportSourceView>(await h.Host.SendAsync(HttpMethod.Put, $"/import/sources/{h.SourceId}",
            new { pathMappings = new[] { new PathMapping("/data", "/media") } }));
        Assert.Equal("Fake fake-instance", view.Name);
        Assert.Single(view.PathMappings);
        await ExpectAsync(h, HttpMethod.Post, $"/import/sources/{h.SourceId}/test", null, HttpStatusCode.Conflict, ImportErrors.SourceArchived);
        await ExpectAsync(h, HttpMethod.Get, $"/import/sources/{h.SourceId}/accounts", null, HttpStatusCode.Conflict, ImportErrors.SourceArchived);
        await ExpectAsync(h, HttpMethod.Put, $"/import/sources/{h.SourceId}/accounts", new { accounts = Array.Empty<object>() }, HttpStatusCode.Conflict, ImportErrors.SourceArchived);
        // Dieselbe Instanz neu anlegen → reaktivieren statt neu (D46).
        await ExpectAsync(h, HttpMethod.Post, "/import/sources", Create(url: "http://fake.invalid:32400/"), HttpStatusCode.Conflict, ImportErrors.SourceArchived);
        // Ein zweites Archivieren ändert nichts.
        Assert.Equal(HttpStatusCode.NoContent, (await h.Host.SendAsync(HttpMethod.Delete, $"/import/sources/{h.SourceId}")).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Reactivate_checks_token_and_instance_and_keeps_the_id(DatabaseKind kind)
    {
        await using var h = await SourcesHarness.StartSourcesAsync(kind, postgres);
        await ExpectAsync(h, HttpMethod.Post, $"/import/sources/{h.SourceId}/reactivate", new { url = NewUrl, token = "t" }, HttpStatusCode.Conflict, ImportErrors.SourceNotArchived);
        Assert.Equal(HttpStatusCode.NoContent, (await h.Host.SendAsync(HttpMethod.Delete, $"/import/sources/{h.SourceId}")).StatusCode);
        h.Fake.InstanceKeys[new Uri(NewUrl)] = "new-instance";

        await ExpectAsync(h, HttpMethod.Post, $"/import/sources/{h.SourceId}/reactivate", new { url = NewUrl }, HttpStatusCode.BadRequest, ImportErrors.TokenRequired);
        await ExpectAsync(h, HttpMethod.Post, $"/import/sources/{h.SourceId}/reactivate", new { url = NewUrl, token = "t" }, HttpStatusCode.Conflict, ImportErrors.SourceInstanceMismatch);
        h.Fake.Reachable = false;
        await ExpectAsync(h, HttpMethod.Post, $"/import/sources/{h.SourceId}/reactivate", new { url = "http://fake.invalid:32400/", token = "t" }, HttpStatusCode.BadRequest, ImportErrors.SourceUnreachable);
        h.Fake.Reachable = true;

        var view = await h.Host.ReadAsync<ImportSourceView>(await h.Host.SendAsync(HttpMethod.Post, $"/import/sources/{h.SourceId}/reactivate",
            new { url = "http://fake.invalid:32400/", token = "new-token" }));
        Assert.Equal(h.SourceId, view.Id);
        Assert.Null(view.ArchivedAt);
        Assert.True(view.HasToken);
        Assert.Equal("fake-instance", view.SourceInstanceKey);
        Assert.Equal(HttpStatusCode.NoContent, (await h.Host.SendAsync(HttpMethod.Delete, $"/import/sources/{h.SourceId}")).StatusCode);

        view = await h.Host.ReadAsync<ImportSourceView>(await h.Host.SendAsync(HttpMethod.Post, $"/import/sources/{h.SourceId}/reactivate",
            new { url = NewUrl, token = "t", acceptNewInstance = true }));
        Assert.Equal("new-instance", view.SourceInstanceKey);

        await using var db = await h.Host.ContextAsync();
        var audits = await db.SecurityAudits.Where(a => a.Kind == SecurityAuditKind.ImportSourceReactivated).ToListAsync(Ct);
        Assert.Equal(2, audits.Count);
        Assert.Contains(audits, a => a.Detail.Contains("\"newInstance\":true", StringComparison.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Purge_removes_source_items_parked_events_and_offsets_but_keeps_matched_events(DatabaseKind kind)
    {
        await using var h = await SourcesHarness.StartSourcesAsync(kind, postgres);
        var userId = await h.AddUserAsync("anna", h.LibraryId);
        var movie = await h.Host.AddItemAsync(h.LibraryId, VideoKinds.Movie, "Movie");
        await h.AddImportedAsync(userId, movie.Id, "m1", events: 2, offset: 3);
        await h.AddUnmatchedAsync(userId, "u1", parked: 3, firstEvent: 10);
        await RebuildAsync(h, movie.Id);

        var accepted = await h.Host.ReadAsync<JobAccepted>(await h.Host.SendAsync(HttpMethod.Delete, $"/import/sources/{h.SourceId}?purge=true"), HttpStatusCode.Accepted);
        var job = await h.Host.WaitForJobAsync(accepted.JobId);
        Assert.Equal(JobKinds.ImportPurge, job.Kind);

        await using var db = await h.Host.ContextAsync();
        Assert.NotNull((await db.ImportSources.SingleAsync(s => s.Id == h.SourceId, Ct)).ArchivedAt);
        Assert.Equal(0, await db.ImportSourceItems.CountAsync(Ct));
        Assert.Equal(0, await db.ImportSourceItemKeys.CountAsync(Ct));
        Assert.Equal(0, await db.ImportRecords.CountAsync(Ct));
        Assert.Equal(0, await db.PlayEvents.CountAsync(e => e.ItemId == null, Ct));
        Assert.Equal(2, await db.PlayEvents.CountAsync(e => e.ItemId == movie.Id, Ct));
        Assert.Equal(2, (await db.UserItemStates.SingleAsync(s => s.ItemId == movie.Id, Ct)).PlayCount);
        Assert.Single(await db.ImportAccountMaps.Where(m => m.ImportSourceId == h.SourceId).ToListAsync(Ct));
        var audit = await db.SecurityAudits.SingleAsync(a => a.Kind == SecurityAuditKind.ImportSourcePurged, Ct);
        Assert.Equal(h.Host.AdminId, audit.ActorId);
        Assert.Contains("\"parked-events\":3", audit.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Purge_of_a_reactivated_source_fails_without_change(DatabaseKind kind)
    {
        await using var h = await SourcesHarness.StartSourcesAsync(kind, postgres);
        var userId = await h.AddUserAsync("anna", h.LibraryId);
        await h.AddUnmatchedAsync(userId, "u1", parked: 1, firstEvent: 0);
        // Läuft der Job erst nach dem Reaktivieren (Quelle aktiv), darf er nichts löschen.
        var scheduler = h.Host.Host.Services.GetRequiredService<IJobScheduler>();
        var job = await scheduler.EnqueueAsync(new JobRequest(JobKinds.ImportPurge, JobTargetTypes.ImportSource, h.SourceId), Ct);
        await h.Host.WaitForJobAsync(job.JobId, JobState.Failed);
        await using var check = await h.Host.ContextAsync();
        Assert.Equal(1, await check.ImportSourceItems.CountAsync(Ct));
        Assert.Equal(ImportErrors.SourceNotArchived, (await check.Jobs.SingleAsync(j => j.Kind == JobKinds.ImportPurge, Ct)).Error);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Accounts_come_with_access_mapping_and_suggestion(DatabaseKind kind)
    {
        await using var h = await SourcesHarness.StartSourcesAsync(kind, postgres);
        var anna = await h.AddUserAsync("Anna", h.LibraryId);
        var bert = await h.AddUserAsync("bert", h.LibraryId);
        h.Fake.Accounts.Add(new SourceAccount("a1", "anna", null, SourceAccountAccess.Full));
        h.Fake.Accounts.Add(new SourceAccount("a2", "Robert", "bert@example.org", SourceAccountAccess.HistoryOnly));
        h.Fake.Accounts.Add(new SourceAccount("a3", "Guest", null, SourceAccountAccess.Unavailable));

        var accounts = await h.Host.ReadAsync<List<ImportAccountView>>(await h.Host.SendAsync(HttpMethod.Get, $"/import/sources/{h.SourceId}/accounts"));
        Assert.Equal([anna, bert, null], accounts.Select(a => a.SuggestedUserId));
        Assert.All(accounts, a => Assert.False(a.Mapped));
        Assert.Equal(SourceAccountAccess.HistoryOnly, accounts[1].Access);

        await ExpectAsync(h, HttpMethod.Put, $"/import/sources/{h.SourceId}/accounts",
            new { accounts = new[] { new { sourceAccountKey = "zz", userId = (Guid?)anna } } }, HttpStatusCode.BadRequest, "request.invalid");
        await ExpectAsync(h, HttpMethod.Put, $"/import/sources/{h.SourceId}/accounts",
            new { accounts = new[] { new { sourceAccountKey = "a1", userId = (Guid?)Guid.NewGuid() } } }, HttpStatusCode.BadRequest, "request.invalid");
        accounts = await h.Host.ReadAsync<List<ImportAccountView>>(await h.Host.SendAsync(HttpMethod.Put, $"/import/sources/{h.SourceId}/accounts",
            new { accounts = new[] { new { sourceAccountKey = "a1", userId = (Guid?)anna }, new { sourceAccountKey = "a3", userId = (Guid?)null } } }));
        Assert.Equal([true, false, true], accounts.Select(a => a.Mapped));
        Assert.Equal(anna, accounts[0].UserId);
        Assert.Null(accounts[2].UserId);

        // Erneut speichern ändert die vorhandene Zeile.
        accounts = await h.Host.ReadAsync<List<ImportAccountView>>(await h.Host.SendAsync(HttpMethod.Put, $"/import/sources/{h.SourceId}/accounts",
            new { accounts = new[] { new { sourceAccountKey = "a1", userId = (Guid?)bert } } }));
        Assert.Equal(bert, accounts[0].UserId);
        await using var db = await h.Host.ContextAsync();
        Assert.Equal(2, await db.ImportAccountMaps.CountAsync(m => m.ImportSourceId == h.SourceId, Ct));
    }

    internal static async Task RebuildAsync(ImportHarness h, params Guid[] itemIds)
    {
        await using var db = await h.Host.ContextAsync();
        var rebuilder = h.Host.Host.Services.GetRequiredService<Snugshelf.Data.History.IPlayCountRebuilder>();
        await rebuilder.RebuildAsync(db, null, itemIds, Ct);
        await db.SaveChangesAsync(Ct);
    }

    internal static async Task ExpectAsync(ImportHarness h, HttpMethod method, string url, object? body, HttpStatusCode status, string code)
    {
        var response = await h.Host.SendAsync(method, url, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == status, $"{method} {url}: {response.StatusCode} {text}");
        Assert.Equal(code, await ItemHost.CodeAsync(response));
    }
}
