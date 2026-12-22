using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Items;

namespace Snugshelf.Core.Tests;

/// <summary>
/// <c>AddedAt</c>-Rangfolge (D19, ARCHITECTURE §5) mit den beiden Pflichtfällen der Roadmap und Belegen für alte MTimes:
/// SABnzbd und NZBGet entpacken mit unrar bzw. 7-Zip, beide setzen die MTime der Datei auf den Wert im Archiv
/// (unrar ohne <c>-tsm-</c>, 7-Zip immer). Ein 2019 gepacktes Release kommt also heute mit MTime 2019 an.
/// </summary>
public class AddedAtRulesTests
{
    private static readonly DateTimeOffset Today = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MTime2019 = new(2019, 3, 14, 21, 7, 0, TimeSpan.Zero);
    private const string ManagerAddon = "org.example.manager";

    [Fact]
    public void MTime_2019_with_arr_date_added_today_gives_today()
    {
        var arrToday = Today.AddHours(-1);
        Assert.Equal(new AddedAtValue(arrToday, AddedAtSource.Provider, ManagerAddon), AddedAtRules.Resolve(Today, Arr(arrToday), null, MTime2019, initialScan: true));
        Assert.Equal(new AddedAtValue(arrToday, AddedAtSource.Provider, ManagerAddon), AddedAtRules.Resolve(Today, Arr(arrToday), null, MTime2019, initialScan: false));
    }

    [Fact]
    public void A_media_manager_date_names_its_addon_and_wins_a_tie_with_the_nfo()
    {
        var added = new DateTimeOffset(2023, 4, 5, 0, 0, 0, TimeSpan.Zero);
        var manager = new ManagerDate(added, "org.example.manager");
        Assert.Equal(new AddedAtValue(added, AddedAtSource.Provider, "org.example.manager"), AddedAtRules.Resolve(Today, manager, added, MTime2019, initialScan: true));
        Assert.Equal(new AddedAtValue(added, AddedAtSource.Provider, "org.example.manager"), AddedAtRules.Reapply(AddedAtSource.Scan, Today, manager, added.AddDays(1)));
        Assert.Equal(new AddedAtValue(added.AddDays(-1), AddedAtSource.Provider, TransitionalAddedAtProviders.Nfo),
            AddedAtRules.Resolve(Today, manager, added.AddDays(-1), MTime2019, initialScan: false));
    }

    [Fact]
    public void File_found_by_a_later_scan_with_mtime_2019_gives_the_time_found()
    {
        Assert.Equal(new AddedAtValue(Today, AddedAtSource.Scan), AddedAtRules.Resolve(Today, null, null, MTime2019, initialScan: false));
    }

    [Theory]
    [InlineData("SABnzbd: Release.2019.1080p.BluRay.x264-GRP entpackt mit unrar x -o+ (MTime aus dem RAR)")]
    [InlineData("NZBGet: Unpack über unrar bzw. 7z x (MTime aus dem Archiv)")]
    [InlineData("Umzug mit rsync -a bzw. cp -p (MTime erhalten)")]
    public void Unpacked_release_with_old_mtime_counts_only_in_the_initial_scan(string evidence)
    {
        Assert.False(string.IsNullOrEmpty(evidence));
        Assert.Equal(new AddedAtValue(MTime2019, AddedAtSource.MTime), AddedAtRules.Resolve(Today, null, null, MTime2019, initialScan: true));
        Assert.Equal(new AddedAtValue(Today, AddedAtSource.Scan), AddedAtRules.Resolve(Today, null, null, MTime2019, initialScan: false));
    }

    [Fact]
    public void Reliable_sources_take_the_minimum_and_beat_the_mtime()
    {
        var nfo = new DateTimeOffset(2021, 1, 2, 0, 0, 0, TimeSpan.Zero);
        var arr = new DateTimeOffset(2022, 5, 6, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(new AddedAtValue(nfo, AddedAtSource.Provider, TransitionalAddedAtProviders.Nfo), AddedAtRules.Resolve(Today, Arr(arr), nfo, MTime2019, initialScan: true));
        Assert.Equal(new AddedAtValue(arr, AddedAtSource.Provider, ManagerAddon), AddedAtRules.Resolve(Today, Arr(arr), null, MTime2019, initialScan: true));
    }

    [Fact]
    public void Implausible_values_are_ignored()
    {
        var future = Today.AddDays(3);
        var ancient = new DateTimeOffset(1985, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(new AddedAtValue(Today, AddedAtSource.Scan), AddedAtRules.Resolve(Today, Arr(future), ancient, ancient, initialScan: true));
        Assert.Equal(new AddedAtValue(Today, AddedAtSource.Scan), AddedAtRules.Resolve(Today, null, null, future, initialScan: true));
    }

    [Fact]
    public void Reapply_replaces_mtime_and_scan_in_both_directions_but_keeps_reliable_sources()
    {
        var arr = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(new AddedAtValue(arr, AddedAtSource.Provider, ManagerAddon), AddedAtRules.Reapply(AddedAtSource.MTime, Today, Arr(arr), null));
        Assert.Equal(new AddedAtValue(arr, AddedAtSource.Provider, ManagerAddon), AddedAtRules.Reapply(AddedAtSource.Scan, Today, Arr(arr), null));
        Assert.Null(AddedAtRules.Reapply(AddedAtSource.Provider, Today, Arr(arr), null));
        Assert.Null(AddedAtRules.Reapply(AddedAtSource.Import, Today, Arr(arr), null));
        Assert.Null(AddedAtRules.Reapply(AddedAtSource.Scan, Today, null, null));
    }

    [Fact]
    public void Reliable_import_replaces_mtime_and_scan_in_both_directions()
    {
        var plex = new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(new AddedAtValue(plex, AddedAtSource.Import), AddedAtRules.ApplyImport(MTime2019, AddedAtSource.MTime, plex, reliable: true, Today));
        Assert.Equal(new AddedAtValue(plex, AddedAtSource.Import), AddedAtRules.ApplyImport(Today, AddedAtSource.Scan, plex, reliable: true, Today));
    }

    [Fact]
    public void Reliable_import_moves_reliable_values_only_earlier()
    {
        var arr = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var earlier = arr.AddDays(-10);
        Assert.Equal(new AddedAtValue(earlier, AddedAtSource.Import), AddedAtRules.ApplyImport(arr, AddedAtSource.Provider, earlier, reliable: true, Today));
        Assert.Null(AddedAtRules.ApplyImport(arr, AddedAtSource.Provider, arr.AddDays(10), reliable: true, Today));
        Assert.Null(AddedAtRules.ApplyImport(arr, AddedAtSource.Import, arr, reliable: true, Today));
    }

    [Fact]
    public void File_time_from_the_source_only_replaces_a_later_scan_value()
    {
        Assert.Equal(new AddedAtValue(MTime2019, AddedAtSource.MTime), AddedAtRules.ApplyImport(Today, AddedAtSource.Scan, MTime2019, reliable: false, Today));
        Assert.Null(AddedAtRules.ApplyImport(MTime2019.AddDays(1), AddedAtSource.MTime, MTime2019, reliable: false, Today));
        Assert.Null(AddedAtRules.ApplyImport(Today, AddedAtSource.Provider, MTime2019, reliable: false, Today));
        Assert.Null(AddedAtRules.ApplyImport(MTime2019.AddDays(-1), AddedAtSource.Scan, MTime2019, reliable: false, Today));
    }

    [Fact]
    public void Implausible_import_values_change_nothing()
    {
        var ancient = new DateTimeOffset(1985, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Null(AddedAtRules.ApplyImport(Today, AddedAtSource.Scan, ancient, reliable: true, Today));
        Assert.Null(AddedAtRules.ApplyImport(Today, AddedAtSource.Scan, Today.AddDays(2), reliable: true, Today));
    }

    private static ManagerDate Arr(DateTimeOffset at) => new(at, ManagerAddon);
}
