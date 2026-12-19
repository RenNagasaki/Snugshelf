using System.Diagnostics;
using Snugshelf.Core.Data;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Benchmarks;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.ItemState;

/// <summary>
/// Messwert ohne Grenze (Plan <c>m2-state</c>, D76): <c>PUT /items/{id}/state</c> über die Grenze von 5.000 Episoden,
/// „Staffel gesehen“ und „Serie ungesehen“ im Wechsel, je Aufruf über HTTP. Nur mit <c>SNUGSHELF_BENCHMARK=1</c>
/// (<c>tools/bench.sh</c>), Werte in <c>src/Snugshelf.Server/Api/CLAUDE.md</c> › „Benutzerstatus“.
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class ItemStateBenchmark(PostgresFixture postgres)
{
    private const int Rounds = 5;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Season_with_5000_episodes_watched_and_show_unwatched(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (library, show, season) = await ItemStateSeed.SeasonWithEpisodesAsync(host, UserItemStateService.MaxEpisodes);
        var user = await ItemStateSeed.UserWithAccessAsync(host, library);

        var watched = new List<double>();
        var unwatched = new List<double>();
        for (var round = 0; round < Rounds; round++)
        {
            var watch = Stopwatch.StartNew();
            var afterWatch = await host.ReadAsync<UserStateView>(await host.SendAsync(HttpMethod.Put, $"/items/{season.Id}/state", new { watched = true }, user));
            watched.Add(watch.Elapsed.TotalMilliseconds);
            Assert.Equal(0, afterWatch.UnwatchedCount);

            var unwatch = Stopwatch.StartNew();
            var afterUnwatch = await host.ReadAsync<UserStateView>(await host.SendAsync(HttpMethod.Put, $"/items/{show.Id}/state", new { watched = false }, user));
            unwatched.Add(unwatch.Elapsed.TotalMilliseconds);
            Assert.Equal(UserItemStateService.MaxEpisodes, afterUnwatch.UnwatchedCount);
        }

        await Bench.ReportAsync($"item-state {kind}: {UserItemStateService.MaxEpisodes} episodes, {Rounds} rounds, season watched first " +
            $"{Bench.Ms(watched[0])}, p50 {Bench.Ms(Bench.Percentile(watched, 50))}, max {Bench.Ms(watched.Max())}; show unwatched first " +
            $"{Bench.Ms(unwatched[0])}, p50 {Bench.Ms(Bench.Percentile(unwatched, 50))}, max {Bench.Ms(unwatched.Max())}");
    }
}
