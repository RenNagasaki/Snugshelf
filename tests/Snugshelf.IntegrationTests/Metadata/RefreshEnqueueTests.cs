using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>Was ein Scan per <c>ItemsScanned</c> zum Refresh einstellt (Längengrenze von <c>Job.Parameters</c>).</summary>
public sealed class RefreshEnqueueTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_scan_with_more_episodes_than_the_id_limit_refreshes_just_its_shows(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Shows", LibraryTypeNames.Shows, host.Folder("shows"));
        var now = DateTimeOffset.UtcNow;
        Item New(ItemKind itemKind, string title, Guid? parent, int? index = null) => new()
        {
            LibraryId = library.Id, ParentId = parent, Kind = itemKind, Title = title, SortTitle = title, IndexNumber = index,
            AddedAt = now, AddedAtSource = AddedAtSource.Scan, CreatedAt = now, UpdatedAt = now,
        };
        var scanned = new List<Guid>();
        var shows = new List<Guid>();
        await using (var context = await host.ContextAsync())
        {
            foreach (var title in new[] { "Show A", "Show B" })
            {
                var show = New(VideoKinds.Show, title, null);
                var season = New(VideoKinds.Season, "Season 1", show.Id, 1);
                var episodes = Enumerable.Range(1, JobParameterLimits.MaxIds / 2 + 50).Select(i => New(VideoKinds.Episode, $"Episode {i}", season.Id, i)).ToList();
                context.Items.AddRange([show, season, .. episodes]);
                shows.Add(show.Id);
                scanned.AddRange([show.Id, season.Id, .. episodes.Select(e => e.Id)]);
            }
            await context.SaveChangesAsync(Ct);
        }

        host.Host.Services.GetRequiredService<IEventBus>().Publish(new ItemsScanned(library.Id, scanned));

        var job = await WaitForRefreshAsync(host, library.Id);
        var parameters = System.Text.Json.JsonSerializer.Deserialize<MetadataRefreshJobParameters>(job.Parameters, JobJson.Options)!;
        Assert.Equal(shows.Order(), parameters.ItemIds!.Order());
    }

    private static async Task<Job> WaitForRefreshAsync(ItemHost host, Guid libraryId)
    {
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (true)
        {
            await using var context = await host.ContextAsync();
            if (await context.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.Kind == JobKinds.MetadataRefresh && j.TargetId == libraryId, Ct) is { } job)
                return job;
            if (DateTime.UtcNow > deadline)
                Assert.Fail("No metadata-refresh was queued for the library.");
            await Task.Delay(20, Ct);
        }
    }
}
