using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Scanning;

/// <summary>
/// A scan whose Sonarr is too slow for the time the addon <c>snugshelf.arr</c> has for the added dates (14 minutes, D180), on the
/// clock of the host: the finished series count, the rest follows with the next full scan. Both providers.
/// </summary>
public sealed class PartialArrDatesScanTests(PostgresFixture postgres)
{
    private const int Series = 40;
    private const int AtOnce = 4;
    private const int Rounds = 9;
    private static readonly TimeSpan CallTime = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan DatesTime = TimeSpan.FromMinutes(14);
    private static readonly DateTimeOffset FileTime = new(2019, 3, 14, 21, 7, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Added(int Series, DateTimeOffset At, AddedAtSource Source, string? Provider);

    private static Added FromArr(int series) => new(series, ScanHarness.Start.AddDays(-series), AddedAtSource.Provider, "snugshelf.arr");

    private static Added FromFile(int series) => new(series, FileTime, AddedAtSource.MTime, null);

    private static void AddSeries(ScanHarness h, string root, int id)
    {
        var folder = string.Create(CultureInfo.InvariantCulture, $"Show {id:00}");
        var path = ScanHarness.Write(root, $"{folder}/Season 01/{folder} - S01E01.mkv", mtime: FileTime);
        h.Arr.Scenario!.Series.Add(new JsonObject
        {
            ["id"] = id, ["title"] = folder, ["path"] = Path.Combine(root, folder), ["statistics"] = new JsonObject { ["episodeFileCount"] = 1 },
        });
        h.Arr.Scenario.EpisodeFiles.Add(new JsonObject
        {
            ["id"] = id, ["seriesId"] = id, ["seasonNumber"] = 1, ["path"] = path, ["size"] = 5, ["dateAdded"] = FromArr(id).At,
        });
    }

    private static async Task<List<Added>> EpisodesAsync(ScanHarness h, Guid libraryId)
    {
        await using var db = await h.ContextAsync();
        var rows = await (from file in db.MediaFiles.AsNoTracking()
                          join version in db.MediaVersions on file.MediaVersionId equals version.Id
                          join item in db.Items on version.ItemId equals item.Id
                          where item.LibraryId == libraryId && item.Kind == VideoKinds.Episode
                          orderby file.Path
                          select new { file.Path, item.AddedAt, item.AddedAtSource, item.AddedAtProvider }).ToListAsync(Ct);
        return [.. rows.Select(r => new Added(int.Parse(Path.GetFileName(r.Path).AsSpan("Show ".Length, 2), CultureInfo.InvariantCulture),
            r.AddedAt, r.AddedAtSource, r.AddedAtProvider))];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_scan_keeps_the_dates_sonarr_gave_in_time_and_the_next_full_scan_adds_the_rest(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("tv");
        for (var id = 1; id <= Series; id++)
            AddSeries(h, root, id);
        var library = await h.CreateLibraryAsync(VideoTypeNames.Shows, root);
        await ScanTests.AddInstancesAsync(h, ArrApp.Sonarr);
        using var waiting = new SemaphoreSlim(0);
        h.Arr.Delay = (request, cancellationToken) =>
        {
            if (request.Path != "/api/v3/episodefile")
                return Task.CompletedTask;
            var answer = Task.Delay(CallTime, h.Time, cancellationToken);
            waiting.Release();
            return answer;
        };
        async Task AdvanceWhenAllWaitAsync(TimeSpan by)
        {
            for (var call = 0; call < AtOnce; call++)
                Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(30), Ct), "Sonarr was not asked for the next series.");
            h.Time.Advance(by);
        }

        var scan = h.ScanAsync(library.Id);
        for (var round = 0; round < Rounds; round++)
            await AdvanceWhenAllWaitAsync(CallTime);
        await AdvanceWhenAllWaitAsync(DatesTime - (Rounds * CallTime));
        var first = await scan;

        Assert.Equal(Series, first.Added);
        const int inTime = Rounds * AtOnce;
        Assert.Equal([.. Enumerable.Range(1, inTime).Select(FromArr), .. Enumerable.Range(inTime + 1, Series - inTime).Select(FromFile)],
            await EpisodesAsync(h, library.Id));
        await using (var db = await h.ContextAsync())
            Assert.Empty(await db.AdminNotices.AsNoTracking().Where(n => n.Code == "addon.handler_failed").ToListAsync(Ct));

        h.Arr.Delay = null;
        var second = await h.ScanAsync(library.Id);

        Assert.Equal(0, second.Added);
        Assert.Equal(Enumerable.Range(1, Series).Select(FromArr), await EpisodesAsync(h, library.Id));
    }
}
