using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Scheduling;
using Snugshelf.Scanning.Triggers;

namespace Snugshelf.Scanning.Tests;

/// <summary>Auslöser (ARCHITECTURE §5): Entprellung, Zeitplan, Ziel eines Watcher-Ereignisses, Umfang eines Teil-Scans.</summary>
public class TriggerTests
{
    private static readonly string Root = OperatingSystem.IsWindows() ? @"C:\media\shows" : "/media/shows";

    private static string P(params string[] parts) => Path.Combine([Root, .. parts]);

    [Fact]
    public void Debouncer_waits_for_quiet_and_groups_folders_per_library()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero));
        var debouncer = new FolderDebouncer(time, TimeSpan.FromSeconds(30));
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        debouncer.Touch(a, "/x/Show A");
        debouncer.Touch(b, "/y/Movie");
        time.Advance(TimeSpan.FromSeconds(20));
        debouncer.Touch(a, "/x/Show B");
        debouncer.Touch(a, "/x/Show A");
        Assert.Empty(debouncer.TakeDue());

        time.Advance(TimeSpan.FromSeconds(15));
        var due = debouncer.TakeDue();
        Assert.Equal([(b, (IReadOnlyList<string>)["/y/Movie"])], due.Select(d => (d.LibraryId, d.Folders)).ToList(), new DueComparer());

        time.Advance(TimeSpan.FromSeconds(30));
        due = debouncer.TakeDue();
        Assert.Equal(["/x/Show A", "/x/Show B"], Assert.Single(due).Folders);
        Assert.Empty(debouncer.TakeAll());

        debouncer.Touch(a, "/x/Show C");
        Assert.Equal(["/x/Show C"], Assert.Single(debouncer.TakeAll()).Folders);
    }

    private sealed class DueComparer : IEqualityComparer<(Guid, IReadOnlyList<string>)>
    {
        public bool Equals((Guid, IReadOnlyList<string>) x, (Guid, IReadOnlyList<string>) y) => x.Item1 == y.Item1 && x.Item2.SequenceEqual(y.Item2);

        public int GetHashCode((Guid, IReadOnlyList<string>) obj) => obj.Item1.GetHashCode();
    }

    [Fact]
    public void Schedule_is_due_once_per_occurrence_in_the_server_time_zone()
    {
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var at = new DateTimeOffset(2026, 11, 20, 2, 59, 0, TimeSpan.Zero); // 03:59 in Berlin
        Assert.True(CronPlan.IsDue("0 4 * * *", berlin, at, at.AddMinutes(1)));
        Assert.False(CronPlan.IsDue("0 4 * * *", berlin, at.AddMinutes(1), at.AddMinutes(2)));
        Assert.False(CronPlan.IsDue("0 4 * * *", TimeZoneInfo.Utc, at, at.AddMinutes(1)));
        Assert.False(CronPlan.IsDue(null, berlin, at, at.AddDays(1)));
        Assert.False(CronPlan.IsDue("not cron", berlin, at, at.AddDays(1)));
    }

    [Fact]
    public void Time_zone_falls_back_to_utc()
    {
        Assert.Equal("Europe/Berlin", CronPlan.Zone("Europe/Berlin").Id);
        Assert.Equal(TimeZoneInfo.Utc, CronPlan.Zone("Not/AZone"));
    }

    [Fact]
    public void Watch_target_is_the_top_folder_below_the_library_folder()
    {
        Assert.Equal(P("Dark (2017)"), ScanTriggerService.WatchTarget(Root, P("Dark (2017)", "Season 01", "Dark - S01E01.mkv")));
        Assert.Equal(Root, ScanTriggerService.WatchTarget(Root, P("Dark (2017)")));
        var existing = Path.Combine(Path.GetTempPath(), "snugshelf-watch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(existing, "New Show"));
        try
        {
            Assert.Equal(Path.Combine(existing, "New Show"), ScanTriggerService.WatchTarget(existing, Path.Combine(existing, "New Show")));
        }
        finally
        {
            Directory.Delete(existing, recursive: true);
        }
        Assert.Equal(Root, ScanTriggerService.WatchTarget(Root, P("Loose.S01E01.mkv")));
        Assert.Null(ScanTriggerService.WatchTarget(Root, P(".snugshelf-trash", "x.mkv")));
        Assert.Null(ScanTriggerService.WatchTarget(Root, P("Dark (2017)", ".partial", "x.mkv")));
        Assert.Null(ScanTriggerService.WatchTarget(Root, Root + "-other" + Path.DirectorySeparatorChar + "x.mkv"));
    }

    [Fact]
    public void Partial_scan_keeps_only_folders_inside_the_library_and_collapses_nested_ones()
    {
        var folder = new LibraryFolder { Path = Root };
        var other = new LibraryFolder { Path = Root + "-4k" };
        var roots = ScanScope.Resolve([folder, other],
        [
            P("Dark (2017)"), P("Dark (2017)", "Season 01"), Root + "-4k" + Path.DirectorySeparatorChar + "Dune", "/elsewhere/Show", "relative/path",
        ]);
        Assert.Equal([(Root + "-4k" + Path.DirectorySeparatorChar + "Dune", other), (P("Dark (2017)"), folder)], roots.Select(r => (r.Path, r.Folder)));
        Assert.Equal([Root, Root + "-4k"], ScanScope.Resolve([folder, other], null).Select(r => r.Path));
    }
}
