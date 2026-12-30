using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Addons.YouTubeUnavailable;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Addons.ArrUnavailable;

/// <summary>ADDONS.md 9.2: the scanner's date added skips the bundled <c>snugshelf.arr</c> while it is off. Both providers.</summary>
public sealed class ArrScanOffTests(PostgresFixture postgres)
{
    private const string Lanterns = "Paper Lanterns (2020)/Paper Lanterns (2020) [Bluray-1080p].mkv";
    private const string Bells = "Distant Bells (2019)/Distant Bells (2019).mkv";
    private const string LowWater = "Tidal Hours (2021)/Season 01/Tidal Hours (2021) - S01E01 - Low Water [WEBDL-1080p].mkv";

    private static readonly DateTimeOffset MTime = new(2022, 5, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LanternsAtRadarr = new(2023, 5, 2, 3, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset BellsAtRadarr = new(2021, 3, 2, 3, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LowWaterAtSonarr = new(2023, 6, 1, 19, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task ScanAsync(ArrOffScene scene, Guid library)
    {
        using var accepted = await scene.Host.SendAsync(HttpMethod.Post, $"/libraries/{library}/scan");
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        await scene.Host.WaitForIdleAsync(JobKinds.Scan);
        await using var db = await scene.Host.ContextAsync();
        Assert.All(await db.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.Scan).ToListAsync(Ct), j => Assert.Equal((JobState.Succeeded, (string?)null), (j.State, j.Error)));
    }

    private static async Task<(DateTimeOffset, AddedAtSource, string?)> AddedAsync(ArrOffScene scene, ItemKind kind, string fileEnd)
    {
        await using var db = await scene.Host.ContextAsync();
        var item = await (from file in db.MediaFiles
                          join version in db.MediaVersions on file.MediaVersionId equals version.Id
                          join leaf in db.Items on version.ItemId equals leaf.Id
                          where file.Path.EndsWith(fileEnd)
                          select leaf).AsNoTracking().SingleAsync(Ct);
        Assert.Equal(kind, item.Kind);
        return (item.AddedAt, item.AddedAtSource, item.AddedAtProvider);
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, NotLoaded.Disabled)]
    [InlineData(DatabaseKind.Postgres, NotLoaded.Failed)]
    [InlineData(DatabaseKind.Sqlite, NotLoaded.Disabled)]
    [InlineData(DatabaseKind.Sqlite, NotLoaded.Failed)]
    public async Task A_scan_succeeds_without_arr_dates_and_takes_them_again_once_the_addon_is_back(DatabaseKind kind, NotLoaded reason)
    {
        await using var scene = await ArrOffScene.StartAsync(kind, postgres, scans: true);
        ScanHarness.Write(scene.MovieFolder, Lanterns, mtime: MTime);
        await ScanAsync(scene, scene.Movies);
        Assert.Equal((LanternsAtRadarr, AddedAtSource.Provider, AddonFixtures.ArrId), await AddedAsync(scene, VideoKinds.Movie, Lanterns));

        await scene.RestartOffAsync(reason);
        ScanHarness.Write(scene.MovieFolder, Bells, mtime: MTime);
        ScanHarness.Write(scene.ShowFolder, LowWater, mtime: MTime);
        await ScanAsync(scene, scene.Movies);
        await ScanAsync(scene, scene.Shows);

        // Later files count from the scan that found them, those of a first scan from their file time.
        Assert.Equal((scene.Clock.GetUtcNow(), AddedAtSource.Scan, (string?)null), await AddedAsync(scene, VideoKinds.Movie, Bells));
        Assert.Equal((MTime, AddedAtSource.MTime, (string?)null), await AddedAsync(scene, VideoKinds.Episode, LowWater));
        Assert.Equal((LanternsAtRadarr, AddedAtSource.Provider, AddonFixtures.ArrId), await AddedAsync(scene, VideoKinds.Movie, Lanterns));
        Assert.Empty(scene.Arr.Log);

        await scene.RestartOnAsync();
        await ScanAsync(scene, scene.Movies);
        await ScanAsync(scene, scene.Shows);

        Assert.Equal((BellsAtRadarr, AddedAtSource.Provider, AddonFixtures.ArrId), await AddedAsync(scene, VideoKinds.Movie, Bells));
        Assert.Equal((LowWaterAtSonarr, AddedAtSource.Provider, AddonFixtures.ArrId), await AddedAsync(scene, VideoKinds.Episode, LowWater));
    }
}
