using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Import.Matching;
using Snugshelf.IntegrationTests.Cleanup.Rules;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Schedule;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.Metadata.Items;
using Snugshelf.Scanning.Probing;
using Snugshelf.Server.Api;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;
using static Snugshelf.IntegrationTests.Kinds.TestLibraryTypes;

namespace Snugshelf.IntegrationTests.Kinds;

/// <summary>
/// Items of a kind no library type registers are inert (D165 decision 7, the later "addon disabled" case): no item
/// operation serves them, nothing plays, schedules, matches or deletes them, and scan, refresh, cleanup preview and
/// housekeeping succeed with them present. Both providers.
/// </summary>
public sealed class OrphanKindTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ItemKind Orphan = ItemKind.FromStored("orphan");

    /// <summary>Monday 2026-12-07 00:00 UTC.</summary>
    private static readonly DateTimeOffset T = new(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);

    private static Item OrphanItem(Guid libraryId, string title, DateTimeOffset at, Guid? parentId = null, int? index = null) => new()
    {
        LibraryId = libraryId, ParentId = parentId, Kind = Orphan, Title = title, SortTitle = title, IndexNumber = index,
        ParentIndexNumber = parentId is null ? null : 1, AddedAt = at, AddedAtSource = AddedAtSource.Scan, CreatedAt = at, UpdatedAt = at,
    };

    private static async Task InsertOrphansAsync(ItemHost host, DatabaseKind kind, params Item[] orphans)
    {
        await using var db = await host.ContextAsync();
        await OldSchemaRows.InsertAsync(db, kind, orphans, Ct);
    }

    private static async Task<(HttpStatusCode, string)> ProblemOfAsync(ItemHost host, HttpMethod method, string url, object? body = null)
    {
        var response = await host.SendAsync(method, url, body);
        return (response.StatusCode, await ItemHost.CodeAsync(response));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_orphan_is_not_served_played_scheduled_matched_or_chosen_by_cleanup(DatabaseKind kind)
    {
        await using var rig = await ScheduleRig.StartAsync(kind, postgres, T, AddTo);
        var host = rig.Host;
        var scene = new ScheduleScene();
        var films = scene.Library(Films);
        var serien = scene.Library(Serien);
        var film = scene.Seed.Item(films, Film, "Arrival", createdAt: ScheduleScene.Early);
        scene.Seed.Version(film, ScheduleScene.Ms(100));
        var serie = scene.Seed.Item(serien, TestLibraryTypes.Serie, "Dark", createdAt: ScheduleScene.Early);
        var staffel = scene.Seed.Item(serien, Staffel, "Staffel 1", serie, 1, createdAt: ScheduleScene.Early);
        var folge = scene.Seed.Item(serien, Folge, "Anfang", staffel, 1, createdAt: ScheduleScene.Early, seasonNumber: 1);
        scene.Seed.Version(folge, ScheduleScene.Ms(20));
        await rig.SaveAsync(scene);
        var old = T.AddDays(-400);
        var orphanTop = OrphanItem(films.Id, "Arrival Orphan", old);
        var orphanChild = OrphanItem(serien.Id, "Dark Orphan", ScheduleScene.Early, staffel.Id, 2);
        await InsertOrphansAsync(host, kind, orphanTop, orphanChild);
        await using (var db = await host.ContextAsync())
        {
            await db.Items.Where(i => i.Id == film.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.AddedAt, old), Ct);
            foreach (var orphan in new[] { orphanTop, orphanChild })
            {
                var version = new MediaVersion { ItemId = orphan.Id, Runtime = TimeSpan.FromMinutes(20) };
                db.AddRange(version, new MediaFile { MediaVersionId = version.Id, Path = $"/media/{orphan.Id:N}.mkv", MTime = T, Size = 5, Runtime = TimeSpan.FromMinutes(20) });
            }
            db.ExternalIds.Add(new ExternalId { ItemId = orphanTop.Id, Provider = "tmdb", Value = "999" });
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), await ProblemOfAsync(host, HttpMethod.Get, $"/items/{orphanTop.Id}"));
        Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), await ProblemOfAsync(host, HttpMethod.Get, $"/items/{orphanChild.Id}"));
        Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), await ProblemOfAsync(host, HttpMethod.Get, $"/items/{orphanTop.Id}/play-target"));
        Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), await ProblemOfAsync(host, HttpMethod.Put, $"/items/{orphanTop.Id}/state", new { watched = true }));
        Assert.Equal([film.Id], (await host.ReadAsync<ItemCardPage>(await host.SendAsync(HttpMethod.Get, $"/items?libraryId={films.Id}"))).Items.Select(i => i.Id));
        Assert.Equal([folge.Id], (await host.ReadAsync<List<ItemCard>>(await host.SendAsync(HttpMethod.Get, $"/items/{staffel.Id}/children"))).Select(i => i.Id));
        var search = await host.ReadAsync<SearchResult>(await host.SendAsync(HttpMethod.Get, "/search?q=orphan"));
        Assert.Empty(search.Items.Concat(search.Episodes));

        var channels = new ScheduleScene();
        var playlist = channels.Seed.Playlist(rig.AdminId, film, orphanTop);
        var showChannel = channels.Channel(rig.AdminId, T);
        channels.Entry(channels.Block(showChannel, ScheduleScene.EveryDay, 0), ScheduleSourceKind.Show, serie.Id, mode: SchedulePlayMode.Flood);
        var listChannel = channels.Channel(rig.AdminId, T);
        channels.Entry(channels.Block(listChannel, ScheduleScene.EveryDay, 0), ScheduleSourceKind.Playlist, playlist.Id, mode: SchedulePlayMode.Flood);
        await rig.SaveAsync(channels);
        rig.HorizonHours = 3;
        await rig.RunAsync(showChannel.Id);
        await rig.RunAsync(listChannel.Id);
        Assert.Equal([folge.Id], (await rig.RowsAsync(showChannel.Id)).Select(r => r.ItemId).Distinct());
        Assert.Equal([film.Id], (await rig.RowsAsync(listChannel.Id)).Select(r => r.ItemId).Distinct());

        var matcher = host.Host.Services.GetRequiredService<IImportMatcher>();
        await using (var db = await host.ContextAsync())
        {
            var match = await matcher.MatchAsync(db, new SourceSnapshot("1", ImportItemKind.Movie, new Dictionary<string, string> { ["tmdb"] = "999" }, null, null),
                new MatchScope(films.Id, EpisodeOrderingRules.DefaultFileNumbering, [], SourcePlatform.Posix), Ct);
            Assert.Equal((ImportMatchStatus.Unmatched, (Guid?)null), (match.Status, match.ItemId));
        }

        var rule = await host.CreateRuleAsync(new CleanupRuleInput(Name: "Alt", Scope: CleanupScope.Movie, Action: CleanupAction.NotifyOnly,
            LibraryIds: [films.Id], Conditions: And(AddedOver(30))));
        var preview = await host.ReadAsync<CleanupPreview>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/preview"));
        Assert.Equal([film.Id], preview.Items.Select(i => i.ItemId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Scan_refresh_cleanup_preview_and_housekeeping_succeed_with_an_orphan_present(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres, s => s.AddSingleton<IMediaProbe>(new FakeProbe()));
        var folder = host.Folder("filme");
        ScanHarness.Write(folder, "Arrival (2016)/Arrival (2016).mkv");
        var films = await host.CreateLibraryAsync("Filme", Films, folder);
        var old = DateTimeOffset.UtcNow.AddDays(-400);
        var orphan = OrphanItem(films.Id, "Orphan", old);
        await InsertOrphansAsync(host, kind, orphan);

        var scan = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Post, $"/libraries/{films.Id}/scan"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(scan.JobId);
        await host.WaitForIdleAsync(JobKinds.MetadataRefresh);
        var refresh = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Post, $"/libraries/{films.Id}/refresh"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(refresh.JobId);
        Guid film;
        await using (var db = await host.ContextAsync())
        {
            film = await db.Items.Where(i => i.LibraryId == films.Id && i.Kind == Film).Select(i => i.Id).SingleAsync(Ct);
            await db.Items.Where(i => i.Id == film).ExecuteUpdateAsync(u => u.SetProperty(i => i.AddedAt, old), Ct);
        }

        var rule = await host.CreateRuleAsync(new CleanupRuleInput(Name: "Alt", Scope: CleanupScope.Movie, Action: CleanupAction.NotifyOnly,
            LibraryIds: [films.Id], Conditions: And(AddedOver(30))));
        var preview = await host.ReadAsync<CleanupPreview>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/preview"));
        Assert.Equal([film], preview.Items.Select(i => i.ItemId));
        var housekeeping = await host.Host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync(new JobRequest(JobKinds.Housekeeping), Ct);
        await host.WaitForJobAsync(housekeeping.JobId);

        await using var check = await host.ContextAsync();
        var stored = await check.Items.AsNoTracking().SingleAsync(i => i.Id == orphan.Id, Ct);
        Assert.Equal((Orphan, "Orphan", (DateTimeOffset?)null), (stored.Kind, stored.Title, stored.RemovedAt));
        Assert.Equal(2, await check.Items.CountAsync(i => i.LibraryId == films.Id, Ct));
    }
}
