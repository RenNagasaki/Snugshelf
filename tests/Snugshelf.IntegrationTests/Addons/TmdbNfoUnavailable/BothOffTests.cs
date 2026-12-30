using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.IntegrationTests.Addons.TmdbNfoUnavailable;

/// <summary><c>snugshelf.tmdb</c> and <c>snugshelf.nfo</c> off at the start: no provider is left. Both databases.</summary>
public sealed class BothOffTests(PostgresFixture postgres)
{
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_refresh_succeeds_with_the_no_provider_counter_and_changes_nothing(DatabaseKind kind)
    {
        await using var scene = await TmdbNfoScene.StartAsync(kind, postgres);
        var before = await scene.RowsAsync();
        var identity = await scene.IdentityAsync();
        await scene.RestartAsync(tmdb: false, nfo: false, () =>
        {
            File.WriteAllText(scene.MatrixNfoPath, SceneSources.MatrixNfoChanged);
            scene.Clock.Advance(TimeSpan.FromMinutes(5));
        });

        Assert.Empty((await scene.JsonAsync("/metadata-providers"))["providers"]!.AsArray());
        var counters = new List<long>();
        foreach (var library in new[] { scene.Movies, scene.Shows, scene.Series })
            counters.Add((await scene.RefreshAsync(library)).GetProperty(MetadataRefreshJobHandler.NoProviderResult).GetInt64());

        Assert.Equal([6, 1, 2], counters);
        Assert.Empty((await scene.RowsAsync()).ChangesSince(before, stamps: true));
        Assert.Equal(identity, await scene.IdentityAsync());
        Assert.Empty(scene.TmdbCalls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Match_and_candidates_answer_409_no_provider(DatabaseKind kind)
    {
        await using var scene = await TmdbNfoScene.StartAsync(kind, postgres);
        await scene.RestartAsync(tmdb: false, nfo: false);
        var before = await scene.RowsAsync();

        var refused = (HttpStatusCode.Conflict, "metadata.no_provider");
        var answers = new List<(HttpStatusCode, string)>();
        foreach (var item in new[] { scene.Matrix, scene.Harbor })
        {
            answers.Add(await scene.ProblemAsync(HttpMethod.Post, $"/items/{item}/match", new { provider = "tmdb", value = "604" }));
            answers.Add(await scene.ProblemAsync(HttpMethod.Get, $"/items/{item}/match/candidates"));
            answers.Add(await scene.ProblemAsync(HttpMethod.Get, $"/items/{item}/match/candidates?provider=tmdb"));
        }

        Assert.Equal(Enumerable.Repeat(refused, answers.Count), answers);
        Assert.Empty((await scene.RowsAsync()).ChangesSince(before, stamps: true));
    }
}
