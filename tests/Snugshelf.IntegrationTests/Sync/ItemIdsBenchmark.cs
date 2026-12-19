using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Benchmarks;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Sync;

/// <summary>
/// <c>GET /items/ids</c> with 50,000 movies (D157 (5), work package criterion 5): body raw and gzip, p95 of the full answer
/// for a user with library access and <c>MaxAge</c>, and for the admin. Targets: gzip below 1 MB, p95 below 300 ms.
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class ItemIdsBenchmark(PostgresFixture postgres)
{
    private const int Movies = 50_000;
    private const int Rounds = 40;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Id_list_of_50000_movies(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        await using var rig = await SyncRig.StartAsync(kind, postgres);
        var host = rig.Host;
        var library = await host.CreateLibraryAsync("Big", LibraryTypeNames.Movies, host.Folder("big"));
        var now = rig.Time.GetUtcNow();
        for (var batch = 0; batch < Movies / 5_000; batch++)
        {
            await using var db = await host.ContextAsync();
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            db.Items.AddRange(Enumerable.Range(batch * 5_000, 5_000).Select(n => new Item
            {
                LibraryId = library.Id, Kind = VideoKinds.Movie, Title = $"Movie {n}", SortTitle = $"Movie {n}", AddedAt = now, CreatedAt = now,
                AgeRating = n % 4 == 0 ? 16 : 12, EffectiveAgeRating = n % 4 == 0 ? 16 : 12,
            }));
            await db.SaveChangesAsync(Ct);
        }
        var user = await BrowseSeed.UserAsync(host, library.Id);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Patch, $"/users/{user}", new { maxAge = 12 })).StatusCode);

        foreach (var (name, viewer, expected) in new[] { ("user maxAge 12", (Guid?)user, Movies * 3 / 4), ("admin", null, Movies) })
        {
            var timings = new List<double>();
            byte[] body = [];
            for (var round = 0; round < Rounds + 3; round++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/items/ids");
                request.Headers.Authorization = viewer is { } id ? TestAuth.User(id) : TestAuth.Admin(host.AdminId);
                var watch = Stopwatch.StartNew();
                using var response = await host.Client.SendAsync(request, Ct);
                body = await response.Content.ReadAsByteArrayAsync(Ct);
                watch.Stop();
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                if (round >= 3)
                    timings.Add(watch.Elapsed.TotalMilliseconds);
            }
            Assert.Equal(expected, JsonDocument.Parse(body).RootElement.GetProperty("ids").GetArrayLength());
            using var compressed = new MemoryStream();
            await using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
                await gzip.WriteAsync(body, Ct);
            var p95 = Bench.Percentile(timings, 95);
            await Bench.ReportAsync($"ItemIds {kind} {name}: {expected} ids, raw {body.Length / 1024} KiB, gzip {compressed.Length / 1024} KiB, "
                + $"p50 {Bench.Ms(Bench.Percentile(timings, 50))}, p95 {Bench.Ms(p95)}");
            Assert.True(compressed.Length < 1_000_000, $"gzip {compressed.Length} bytes");
            Assert.True(p95 < 300, $"p95 {p95} ms");
        }
    }
}
