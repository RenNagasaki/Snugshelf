using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.Import.Matching;
using Snugshelf.Import.Rematch;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Import;
using Snugshelf.IntegrationTests.Import.Rematch;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Benchmarks;

/// <summary>
/// Ausstiegskriterium M3.5 (ROADMAP, D40): Neuabgleich nach einem Scan mit 1.000 geänderten Identitäten bei 5.000
/// ungematchten Quell-Items und 5 Accounts (25.000 Records, je Record ein geparktes Event) unter 60 s, beide Provider.
/// Gemessen wird der eine <c>import-rematch</c> aus einem <c>ItemIdentityChanged</c> mit 1.000 Items (Start bis Ende des
/// Jobs). Nur mit <c>SNUGSHELF_BENCHMARK=1</c>.
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class RematchBenchmark(PostgresFixture postgres)
{
    private const int SourceItems = 5_000;
    private const int Changed = 1_000;
    private const int Accounts = 5;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rematch_of_1000_identities_takes_less_than_a_minute(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        await using var h = await ImportHarness.StartAsync(kind, postgres);
        var now = DateTimeOffset.UtcNow;
        var users = new List<Guid>();
        for (var u = 0; u < Accounts; u++)
        {
            var user = await h.Host.AddUserAsync();
            users.Add(user);
            await h.MapAccountAsync(h.SourceId, "acc" + u, user);
        }

        var items = new List<Guid>();
        var setup = System.Diagnostics.Stopwatch.StartNew();
        await using (var db = await h.Host.ContextAsync())
        {
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            for (var i = 0; i < SourceItems; i++)
            {
                var item = new Item
                {
                    LibraryId = h.LibraryId, Kind = VideoKinds.Movie, Title = "Movie " + i, SortTitle = "Movie " + i,
                    AddedAt = now, CreatedAt = now, UpdatedAt = now,
                };
                db.Items.Add(item);
                items.Add(item.Id);
                var snapshot = new SourceSnapshot("1", ImportItemKind.Movie, new Dictionary<string, string> { ["tmdb"] = "t" + i }, null, null);
                var source = new ImportSourceItem
                {
                    ImportSourceId = h.SourceId, SourceItemKey = "k" + i, SourceLibraryKey = "1", Kind = ImportItemKind.Movie,
                    Status = ImportMatchStatus.Unmatched, SourceExternalIds = snapshot.ExternalIdsJson(), IdentityHash = snapshot.IdentityHash(),
                    Title = "Film " + i, Year = 2000,
                };
                db.ImportSourceItems.Add(source);
                db.ImportSourceItemKeys.Add(new ImportSourceItemKey { ImportSourceItemId = source.Id, Provider = "tmdb", Value = "t" + i });
                foreach (var user in users)
                {
                    var state = new ImportedSourceState(true, now.AddDays(-10), now.AddDays(-10), 2, 0, 70);
                    db.ImportRecords.Add(new ImportRecord
                    {
                        ImportSourceItemId = source.Id, UserId = user, ImportedAt = now, SourceState = state.ToJson(), LastPlayedAt = state.LastPlayedAt,
                    });
                    db.PlayEvents.Add(new PlayEvent
                    {
                        UserId = user, ItemId = null, PlayedAt = now.AddDays(-10), Origin = PlayOrigin.Import, ImportSourceId = h.SourceId,
                        SourceKey = $"{i}:{user:N}", SourceItemKey = "k" + i,
                    });
                }
                if (i % 500 == 499)
                {
                    db.ChangeTracker.DetectChanges();
                    await db.SaveChangesAsync(Ct);
                    db.ChangeTracker.Clear();
                }
            }
            db.ChangeTracker.DetectChanges();
            await db.SaveChangesAsync(Ct);
            db.ChangeTracker.Clear();
            var ids = items.Take(Changed).Select((id, i) => new ExternalId { ItemId = id, Provider = "tmdb", Value = "t" + i }).ToList();
            db.ExternalIds.AddRange(ids);
            db.ChangeTracker.DetectChanges();
            await db.SaveChangesAsync(Ct);
        }
        setup.Stop();

        var before = await h.RematchJobsAsync();
        h.Host.Host.Services.GetRequiredService<IEventBus>().Publish(new ItemIdentityChanged(h.LibraryId, [.. items.Take(Changed)]));
        var job = await WaitAsync(h, before);
        var duration = job.FinishedAt!.Value - job.StartedAt!.Value;

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal(Changed, job.Result()[RematchResults.Rematched]);
        await using (var db = await h.Host.ContextAsync())
        {
            Assert.Equal(Changed, await db.ImportSourceItems.CountAsync(s => s.Status == ImportMatchStatus.Matched, Ct));
            Assert.Equal(Changed * Accounts, await db.PlayEvents.CountAsync(e => e.ItemId != null, Ct));
            Assert.Equal(Changed * Accounts, await db.UserItemStates.CountAsync(s => s.PlayCount == 2 && s.Watched, Ct));
        }
        await Bench.ReportAsync($"M3.5 rematch {kind}: {Changed} identities, {SourceItems} unmatched source items, {Accounts} accounts "
            + $"({SourceItems * Accounts} records), job {Bench.S(duration)} (limit {Bench.S(Limit)}), setup {Bench.S(setup.Elapsed)}");
        Assert.True(duration < Limit, $"import-rematch took {Bench.S(duration)}");
    }

    /// <summary>Wie <see cref="RematchHarness.NextRematchAsync"/>, mit längerer Frist für den Benchmark.</summary>
    private static async Task<Job> WaitAsync(ImportHarness h, int before)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(5);
        while (true)
        {
            await using var db = await h.Host.ContextAsync();
            var done = await db.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.ImportRematch && (j.State == JobState.Succeeded || j.State == JobState.Failed))
                .OrderBy(j => j.CreatedAt).ToListAsync(Ct);
            if (done.Count > before)
                return done[^1];
            Assert.True(DateTime.UtcNow < deadline, "import-rematch did not finish within 5 minutes.");
            await Task.Delay(200, Ct);
        }
    }
}
