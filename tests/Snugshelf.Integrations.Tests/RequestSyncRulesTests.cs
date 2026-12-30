using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.Integrations.Sync;

namespace Snugshelf.Integrations.Tests;

/// <summary>Rules of the request sync (D146): aired episodes, local presence, download snapshots, timing.</summary>
public sealed class RequestSyncRulesTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static MediaRequest Show(List<int> seasons, Dictionary<int, List<int>>? aired = null, DateTimeOffset? airedAt = null) => new()
    {
        Kind = DiscoverKind.Show,
        CatalogueProvider = "tmdb",
        CatalogueKey = "1399",
        Title = "Show",
        Seasons = seasons,
        AiredEpisodes = aired,
        AiredEpisodesAt = airedAt,
    };

    private static MediaRequest Movie() => new() { Kind = DiscoverKind.Movie, CatalogueProvider = "tmdb", CatalogueKey = "603", Title = "Movie" };

    [Fact]
    public void Aired_episodes_are_null_when_a_requested_season_has_none()
    {
        var aired = RequestSyncRules.AiredEpisodes(Show([1, 2], new Dictionary<int, List<int>> { [1] = [1, 2], [2] = [1], [3] = [1] }));
        Assert.Equal([(1, new[] { 1, 2 }), (2, new[] { 1 })], aired!.OrderBy(a => a.Key).Select(a => (a.Key, a.Value.ToArray())));

        Assert.Null(RequestSyncRules.AiredEpisodes(Show([1, 2], new Dictionary<int, List<int>> { [1] = [1, 2], [2] = [] })));
        Assert.Null(RequestSyncRules.AiredEpisodes(Show([1, 2], new Dictionary<int, List<int>> { [1] = [1] })));
        Assert.Null(RequestSyncRules.AiredEpisodes(Show([1])));
    }

    [Fact]
    public void Local_presence_needs_every_requested_season_in_full()
    {
        var both = new TitlePresence(LocalPresence.Partial, new Dictionary<int, LocalPresence> { [1] = LocalPresence.Full, [2] = LocalPresence.Full }, null);
        var partial = new TitlePresence(LocalPresence.Partial, new Dictionary<int, LocalPresence> { [1] = LocalPresence.Full, [2] = LocalPresence.Partial }, null);
        Assert.True(RequestSyncRules.LocallyPresent(Show([1, 2]), both));
        Assert.False(RequestSyncRules.LocallyPresent(Show([1, 2]), partial));
        Assert.False(RequestSyncRules.LocallyPresent(Show([1, 3]), both));
        Assert.True(RequestSyncRules.LocallyPresent(Movie(), new TitlePresence(LocalPresence.Full, new Dictionary<int, LocalPresence>(), null)));
        Assert.False(RequestSyncRules.LocallyPresent(Movie(), TitlePresence.None));
    }

    [Fact]
    public void Aired_episodes_are_refreshed_at_most_daily_and_only_for_a_season_without_any()
    {
        var day = TimeSpan.FromDays(1);
        var withEmpty = new Dictionary<int, List<int>> { [1] = [1], [2] = [] };
        Assert.True(RequestSyncRules.NeedsAiredRefresh(Show([1, 2], withEmpty, null), Start, day));
        Assert.False(RequestSyncRules.NeedsAiredRefresh(Show([1, 2], withEmpty, Start.AddHours(-23)), Start, day));
        Assert.True(RequestSyncRules.NeedsAiredRefresh(Show([1, 2], withEmpty, Start.AddDays(-1)), Start, day));
        Assert.False(RequestSyncRules.NeedsAiredRefresh(Show([1], withEmpty, null), Start, day));
        Assert.False(RequestSyncRules.NeedsAiredRefresh(Movie(), Start, day));
    }

    [Fact]
    public void Schedule_runs_at_once_then_every_interval_and_early_after_a_quiet_trigger()
    {
        var time = new FakeTimeProvider(Start);
        var schedule = new RequestSyncSchedule(time, TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(1));
        Assert.True(schedule.IsDue());
        schedule.Started();
        Assert.False(schedule.IsDue());

        time.Advance(TimeSpan.FromSeconds(10));
        schedule.Trigger();
        time.Advance(TimeSpan.FromSeconds(14));
        Assert.False(schedule.IsDue());
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(schedule.IsDue());
        schedule.Started();
        Assert.False(schedule.Triggered);

        // Triggers every 10 s never fall quiet: the first one decides after one minute.
        for (var i = 0; i < 5; i++)
        {
            schedule.Trigger();
            time.Advance(TimeSpan.FromSeconds(10));
            Assert.False(schedule.IsDue());
        }
        schedule.Trigger();
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(schedule.IsDue());
        schedule.Started();

        time.Advance(TimeSpan.FromSeconds(119));
        Assert.False(schedule.IsDue());
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(schedule.IsDue());
    }

    [Fact]
    public void Download_snapshots_stay_ten_minutes_and_go_with_their_instance()
    {
        var time = new FakeTimeProvider(Start);
        var store = new RequestDownloadStore(time, Options.Create(new RequestSyncOptions()));
        var (a, b) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        store.Set(a, [new RequestDownload(a, "31", 0.5, null)]);
        store.Set(b, [new RequestDownload(b, "41", 0.25, null)]);
        Assert.Equal(["31", "41"], store.Current.Select(d => d.EntryKey).Order());

        time.Advance(TimeSpan.FromMinutes(5));
        store.Set(b, [new RequestDownload(b, "41", 0.75, null)]);
        store.Retain(new HashSet<Guid> { a, b });
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal([0.5, 0.75], store.Current.OrderBy(d => d.EntryKey).Select(d => d.Progress));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(["41"], store.Current.Select(d => d.EntryKey));

        store.Retain(new HashSet<Guid> { a });
        Assert.Empty(store.Current);
    }
}
