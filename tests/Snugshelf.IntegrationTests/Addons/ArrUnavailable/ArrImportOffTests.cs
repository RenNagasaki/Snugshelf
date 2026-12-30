using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Addons.YouTubeUnavailable;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Addons.ArrUnavailable;

/// <summary>The watch history import maps its paths with the bundled <c>snugshelf.arr</c> off. Both providers.</summary>
public sealed class ArrImportOffTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset PlayedAt = new(2026, 11, 20, 20, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object State(string item, string play) => new
    {
        sourceItemKey = item, watched = true, watchedAt = PlayedAt, playCount = 1, lastPlayedAt = PlayedAt, positionTicks = 0, rating = (int?)null,
        plays = new[] { new { sourceKey = play, playedAt = PlayedAt } },
    };

    /// <summary>The item has no external id, so only the mapped path can match it.</summary>
    [Theory]
    [InlineData(DatabaseKind.Postgres, NotLoaded.Disabled)]
    [InlineData(DatabaseKind.Postgres, NotLoaded.Failed)]
    [InlineData(DatabaseKind.Sqlite, NotLoaded.Disabled)]
    [InlineData(DatabaseKind.Sqlite, NotLoaded.Failed)]
    public async Task An_import_run_matches_an_item_over_its_path_mapping(DatabaseKind kind, NotLoaded reason)
    {
        await using var scene = await ArrOffScene.StartAsync(kind, postgres, fixtures: AddonFixture.Full);
        await using (var db = await scene.Host.ContextAsync())
            await db.LibraryFolders.ExecuteUpdateAsync(u => u.SetProperty(f => f.InitialScanCompletedAt, PlayedAt), Ct);
        var guide = await scene.Host.AddItemAsync(scene.Movies, VideoKinds.Movie, "Pocket Guide",
            file: Path.Combine(scene.MovieFolder, "Pocket Guide (2010)", "Pocket Guide (2010).mkv"));
        var user = await scene.Host.AddUserAsync();

        await scene.RestartOffAsync(reason);

        var source = await SourceAsync(scene, user, "/elsewhere/movies");
        using (var stored = await scene.Host.FullAsync(HttpMethod.Put, "import/states",
                   new { accounts = new Dictionary<string, object[]> { ["owner"] = [State("1:pocket-guide", "play-1")] } }))
            Assert.Equal(HttpStatusCode.NoContent, stored.StatusCode);
        Assert.Equal("1:lost-reel,1:pocket-guide,1:quiet-harbour", await UnmatchedAsync(scene, source));
        Assert.Empty(await PlaysAsync(scene, user));

        using (var changed = await scene.Host.SendAsync(HttpMethod.Put, $"/import/sources/{source}",
                   new { pathMappings = new[] { new { from = "/fullimport/movies", to = scene.MovieFolder } } }))
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        Assert.Equal("1:lost-reel,1:quiet-harbour", await UnmatchedAsync(scene, source));
        Assert.Equal([(Guid?)guide.Id], await PlaysAsync(scene, user));
        Assert.Empty(scene.Arr.Log);
    }

    private static async Task<Guid> SourceAsync(ArrOffScene scene, Guid user, string from)
    {
        var source = (await scene.Host.ReadAsync<JsonObject>(await scene.Host.SendAsync(HttpMethod.Post, "/import/sources", new
        {
            type = "org.example.full:fullimport", name = "Full", url = "http://full.example.org", token = "secret",
            pathMappings = new[] { new { from, to = scene.MovieFolder } },
            libraries = new[] { new { sourceLibraryKey = "1", libraryId = scene.Movies } },
            parallelMode = true,
        }), HttpStatusCode.Created))["id"]!.GetValue<Guid>();
        await scene.Host.ReadAsync<JsonArray>(await scene.Host.SendAsync(HttpMethod.Put, $"/import/sources/{source}/accounts",
            new { accounts = new[] { new { sourceAccountKey = "owner", userId = (Guid?)user } } }));
        return source;
    }

    /// <summary>The source items a run by hand found no item for.</summary>
    private static async Task<string> UnmatchedAsync(ArrOffScene scene, Guid source)
    {
        var accepted = await scene.Host.ReadAsync<JsonObject>(await scene.Host.SendAsync(HttpMethod.Post, "/import/runs",
            new { importSourceId = source, dryRun = false, watchlist = false }), HttpStatusCode.Accepted);
        var job = accepted["jobId"]!.GetValue<Guid>();
        await scene.Host.WaitForJobAsync(job);
        var listed = Assert.Single((await scene.GetAsync($"/import/runs?importSourceId={source}")).AsArray(), r => r!["jobId"]?.GetValue<Guid>() == job)!;
        var run = await scene.GetAsync($"/import/runs/{listed["id"]!.GetValue<Guid>()}");
        Assert.Equal("succeeded", (string)run["status"]!);
        return string.Join(',', run["report"]!["unmatchedItems"]!.AsArray().Select(u => (string)u!["sourceItemKey"]!).Order(StringComparer.Ordinal));
    }

    private static async Task<List<Guid?>> PlaysAsync(ArrOffScene scene, Guid user)
    {
        await using var db = await scene.Host.ContextAsync();
        return await db.PlayEvents.AsNoTracking().Where(p => p.UserId == user && p.ItemId != null).Select(p => p.ItemId).ToListAsync(Ct);
    }
}
