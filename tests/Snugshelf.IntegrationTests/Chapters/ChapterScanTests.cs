using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Scanning.Probing;

namespace Snugshelf.IntegrationTests.Chapters;

/// <summary>The scan stores the chapters of new and changed files and replaces them file by file.</summary>
public sealed class ChapterScanTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly IReadOnlyList<ProbedChapter> Two =
    [
        new(0, 0, 3_000_000_000, "Opening"),
        new(1, 3_000_000_000, 25_200_000_000, null),
    ];

    private static readonly IReadOnlyList<ProbedChapter> OtherTwo =
    [
        new(0, 0, 1_500_000_000, "Recap"),
        new(1, 1_500_000_000, 20_000_000_000, "Main"),
    ];

    private static ProbeResult Result(IReadOnlyList<ProbedChapter>? chapters) =>
        new("mkv", 8_000_000, 1920, 1080, "SDR", TimeSpan.FromMinutes(42),
            [new ProbedStream(0, MediaStreamType.Video, "h264", null, null, null, true, false, Width: 1920, Height: 1080)],
            chapters);

    private static async Task<List<(long Id, int Index, long Start, long End, string? Title)>> RowsAsync(ScanHarness h, string path)
    {
        await using var db = await h.ContextAsync();
        var fileId = (await db.MediaFiles.SingleAsync(f => f.Path == path, Ct)).Id;
        var rows = await db.MediaChapters.Where(c => c.MediaFileId == fileId).ToListAsync(Ct);
        return rows.OrderBy(c => c.Index).Select(c => (c.Id, c.Index, c.StartTicks, c.EndTicks, c.Title)).ToList();
    }

    private static async Task<DateTimeOffset?> MarkerAsync(ScanHarness h, string path)
    {
        await using var db = await h.ContextAsync();
        return (await db.MediaFiles.SingleAsync(f => f.Path == path, Ct)).ChaptersProbedAt;
    }

    private static IEnumerable<(int, long, long, string?)> Values(IEnumerable<(long Id, int Index, long Start, long End, string? Title)> rows) =>
        rows.Select(r => (r.Index, r.Start, r.End, r.Title));

    private static IEnumerable<(int, long, long, string?)> Values(IEnumerable<ProbedChapter> chapters) =>
        chapters.Select(c => (c.Index, c.StartTicks, c.EndTicks, c.Title));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task New_files_store_their_chapters_and_the_marker_only_when_probed(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var with = ScanHarness.Write(root, "Heat (1995)/Heat (1995).mkv");
        var without = ScanHarness.Write(root, "Ronin (1998)/Ronin (1998).mkv");
        var unreadable = ScanHarness.Write(root, "Alien (1979)/Alien (1979).mkv");
        h.Probe.Override = path => path == with ? Result(Two) : path == without ? Result([]) : null;
        var library = await h.CreateLibraryAsync(VideoTypeNames.Movies, root);

        await h.ScanAsync(library.Id);

        Assert.Equal(Values(Two), Values(await RowsAsync(h, with)));
        Assert.Equal(ScanHarness.Start, await MarkerAsync(h, with));
        Assert.Empty(await RowsAsync(h, without));
        Assert.Equal(ScanHarness.Start, await MarkerAsync(h, without));
        Assert.Empty(await RowsAsync(h, unreadable));
        Assert.Null(await MarkerAsync(h, unreadable));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_changed_part_gets_new_chapters_and_the_other_part_keeps_its_rows(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var cd1 = ScanHarness.Write(root, "Heat (1995)/Heat (1995) - cd1.mkv");
        var cd2 = ScanHarness.Write(root, "Heat (1995)/Heat (1995) - cd2.mkv");
        h.Probe.Override = _ => Result(Two);
        var library = await h.CreateLibraryAsync(VideoTypeNames.Movies, root);
        await h.ScanAsync(library.Id);
        var cd1Before = await RowsAsync(h, cd1);
        Assert.Equal(Values(Two), Values(cd1Before));
        Assert.Equal(Values(Two), Values(await RowsAsync(h, cd2)));

        File.WriteAllText(cd2, "a bigger second part");
        h.Probe.Override = path => path == cd2 ? Result(OtherTwo) : Result(Two);
        h.Probe.Probed.Clear();
        h.Time.Advance(TimeSpan.FromHours(1));
        var changedAt = h.Time.GetUtcNow();
        var summary = await h.ScanAsync(library.Id);

        Assert.Equal(1, summary.Changed);
        Assert.Equal([cd2], h.Probe.Probed);
        Assert.Equal(Values(OtherTwo), Values(await RowsAsync(h, cd2)));
        Assert.Equal(changedAt, await MarkerAsync(h, cd2));
        Assert.Equal(cd1Before, await RowsAsync(h, cd1));
        Assert.Equal(ScanHarness.Start, await MarkerAsync(h, cd1));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_changed_file_that_no_longer_probes_loses_its_chapters_and_marker(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var file = ScanHarness.Write(root, "Heat (1995)/Heat (1995).mkv");
        h.Probe.Override = _ => Result(Two);
        var library = await h.CreateLibraryAsync(VideoTypeNames.Movies, root);
        await h.ScanAsync(library.Id);
        Assert.Equal(2, (await RowsAsync(h, file)).Count);

        File.WriteAllText(file, "a broken bigger file");
        h.Probe.Override = _ => null;
        Assert.Equal(1, (await h.ScanAsync(library.Id)).Changed);

        Assert.Empty(await RowsAsync(h, file));
        Assert.Null(await MarkerAsync(h, file));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unchanged_rescan_does_not_probe_or_touch_the_chapters(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var file = ScanHarness.Write(root, "Heat (1995)/Heat (1995).mkv");
        h.Probe.Override = _ => Result(Two);
        var library = await h.CreateLibraryAsync(VideoTypeNames.Movies, root);
        await h.ScanAsync(library.Id);
        var before = await RowsAsync(h, file);

        h.Probe.Probed.Clear();
        h.Time.Advance(TimeSpan.FromHours(1));
        await h.ScanAsync(library.Id);

        Assert.Empty(h.Probe.Probed);
        Assert.Equal(before, await RowsAsync(h, file));
        Assert.Equal(ScanHarness.Start, await MarkerAsync(h, file));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_missing_file_keeps_its_chapters_and_an_unchanged_return_is_not_probed(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var file = ScanHarness.Write(root, "Heat (1995)/Heat (1995).mkv");
        ScanHarness.Write(root, "Ronin (1998)/Ronin (1998).mkv");
        h.Probe.Override = _ => Result(Two);
        var library = await h.CreateLibraryAsync(VideoTypeNames.Movies, root);
        await h.ScanAsync(library.Id);
        var before = await RowsAsync(h, file);

        File.Delete(file);
        h.Time.Advance(TimeSpan.FromHours(1));
        var missingAt = h.Time.GetUtcNow();
        Assert.Equal(1, (await h.ScanAsync(library.Id)).Missing);
        await using (var db = await h.ContextAsync())
            Assert.Equal(missingAt, (await db.MediaFiles.SingleAsync(f => f.Path == file, Ct)).MissingSince);
        Assert.Equal(before, await RowsAsync(h, file));

        ScanHarness.Write(root, "Heat (1995)/Heat (1995).mkv");
        h.Probe.Probed.Clear();
        h.Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, (await h.ScanAsync(library.Id)).Reappeared);

        Assert.Empty(h.Probe.Probed);
        Assert.Equal(before, await RowsAsync(h, file));
        Assert.Equal(ScanHarness.Start, await MarkerAsync(h, file));
    }
}
