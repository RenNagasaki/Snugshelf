using System.Diagnostics;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Benchmarks;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Cleanup.Rules;

/// <summary>
/// Messwert ohne Grenze (Review <c>m4-web</c> N-13): Live-Vorschau <c>POST /cleanup/rules/{id}/preview</c> über 50.000 Filme
/// je Provider, gespeicherte Regel und zwei Entwürfe. Ergebnis in <c>web/src/cleanup/CLAUDE.md</c> › „Vorschau“.
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class CleanupPreviewBenchmark(PostgresFixture postgres)
{
    private const int Movies = 50_000;
    private const int Batch = 5_000;
    private const int Runs = 5;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Preview_over_50000_movies(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Big", ItemHost.Movies, host.Folder("big"));
        var seed = Stopwatch.StartNew();
        for (var batch = 0; batch < Movies / Batch; batch++)
            await host.AddMoviesAsync(library.Id, Batch, addedDaysAgo: 100 + batch, prefix: $"Film {batch:D2}");
        seed.Stop();
        await host.AddUserAsync();
        await host.AddUserAsync();

        var rule = await host.CreateRuleAsync(new CleanupRuleInput(
            Name: "Bench", Scope: CleanupScope.Movie, Action: CleanupAction.NotifyOnly, LibraryIds: [library.Id], Conditions: And(AddedOver(30))));
        var drafts = new (string Name, CleanupRuleInput? Draft)[]
        {
            ("stored addedDaysAgo > 30 (all match)", null),
            ("draft sizeGb < 1 and addedDaysAgo > 104", new CleanupRuleInput(Conditions: And(
                Leaf(CleanupConditionFields.SizeGb, CleanupConditionOps.Less, 1), AddedOver(104)), Version: rule.Version)),
            ("draft or(watchedBy allUsers, lastPlayedDaysAgo never)", new CleanupRuleInput(Conditions: And(Or(
                WatchedByAll(), new CleanupConditionNode(Field: CleanupConditionFields.LastPlayedDaysAgo, Op: CleanupConditionOps.Never))), Version: rule.Version)),
        };
        var lines = new List<string>();
        foreach (var (name, draft) in drafts)
        {
            await host.ReadAsync<CleanupPreview>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/preview", draft));
            var times = new List<double>();
            CleanupPreview? preview = null;
            for (var n = 0; n < Runs; n++)
            {
                var watch = Stopwatch.StartNew();
                preview = await host.ReadAsync<CleanupPreview>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/preview", draft));
                watch.Stop();
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
            lines.Add($"{name}: p50 {Bench.Ms(Bench.Percentile(times, 50))}, max {Bench.Ms(times.Max())} ({preview!.Count} matches)");
        }
        await Bench.ReportAsync($"Cleanup preview {kind}: {Movies} movies seeded in {Bench.S(seed.Elapsed)}, 3 users; " + string.Join("; ", lines));
    }
}
