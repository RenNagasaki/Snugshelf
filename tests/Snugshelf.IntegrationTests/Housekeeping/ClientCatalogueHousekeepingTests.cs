using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Views.Catalogue;
using static Snugshelf.IntegrationTests.Views.Catalogue.CatalogueSamples;

namespace Snugshelf.IntegrationTests.Housekeeping;

/// <summary>
/// Step <c>client-catalogues</c> (VIEWS.md 6.2): catalogues unused for 180 days go, younger ones stay, and a removed hash
/// is unknown at once even while the store had it cached. Both providers.
/// </summary>
public sealed class ClientCatalogueHousekeepingTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string HashOf(int i) => i.ToString("x64", null);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Removes_catalogues_unused_for_181_days_keeps_179_and_evicts_the_cache(DatabaseKind kind)
    {
        await using var h = await HousekeepingHost.StartAsync(kind, postgres);
        var store = h.Host.Services.GetRequiredService<ClientCatalogueStore>();
        var cached = Accepted(Sample());
        Assert.True(await store.RegisterAsync(cached, Ct));
        Assert.NotNull(await store.FindAsync(cached.Hash, Ct));
        var ages = new Dictionary<string, int> { [HashOf(1)] = 181, [HashOf(2)] = 179, [HashOf(3)] = 181, [HashOf(4)] = 400 };
        await h.SeedAsync(db =>
        {
            foreach (var (hash, days) in ages)
            {
                var at = h.Now - TimeSpan.FromDays(days);
                db.ClientCatalogues.Add(new ClientCatalogue { Hash = hash, Document = "{}", CreatedAt = at, LastUsedAt = at });
            }
        });
        await using (var db = await h.ContextAsync())
        {
            await db.ClientCatalogues.Where(c => c.Hash == cached.Hash)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.LastUsedAt, h.Now - TimeSpan.FromDays(181)), Ct);
        }

        var job = await h.RunAsync(JobKinds.Housekeeping);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal(4, HousekeepingHost.Result(job)["client-catalogues"]);
        await using (var db = await h.ContextAsync())
            Assert.Equal([HashOf(2)], await db.ClientCatalogues.AsNoTracking().Select(c => c.Hash).ToListAsync(Ct));
        Assert.Null(await store.FindAsync(cached.Hash, Ct));
    }
}
