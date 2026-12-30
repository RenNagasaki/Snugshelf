using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.IntegrationTests.Addons.YouTubeUnavailable;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Integrations.Sync;

namespace Snugshelf.IntegrationTests.Addons.ArrUnavailable;

/// <summary>
/// ADDONS.md 9.2 "Requests without a request backend" with the bundled <c>snugshelf.arr</c> disabled or refused at the
/// start. Both providers.
/// </summary>
public sealed class ArrRequestsOffTests(PostgresFixture postgres)
{
    private static readonly (HttpStatusCode, string?) Unavailable = (HttpStatusCode.Conflict, CatalogueErrors.FeatureUnavailable);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static async Task<(bool Requestable, bool Default, bool Default4K, string State)> TitleAsync(ArrOffScene scene, ArrOffSeed seed, string tmdbId)
    {
        var title = await scene.GetAsync("/discover/movie/tmdb:" + tmdbId, seed.Jane);
        return ((bool)title["requestable"]!, (bool)title["rights"]!["hasDefaultTarget"]!, (bool)title["rights"]!["hasDefault4KTarget"]!,
            (string)title["availability"]!["standard"]!["state"]!);
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, NotLoaded.Disabled)]
    [InlineData(DatabaseKind.Postgres, NotLoaded.Failed)]
    [InlineData(DatabaseKind.Sqlite, NotLoaded.Disabled)]
    [InlineData(DatabaseKind.Sqlite, NotLoaded.Failed)]
    public async Task Off_at_the_start_requests_are_refused_and_every_open_one_keeps_its_state(DatabaseKind kind, NotLoaded reason)
    {
        await using var scene = await ArrOffScene.StartAsync(kind, postgres);
        var seed = await ArrOffSeed.AddAsync(scene);
        Assert.Equal((true, true, false, "none"), await TitleAsync(scene, seed, "13"));
        Assert.Equal((true, true, false, "requested"), await TitleAsync(scene, seed, "800032"));
        var rows = await scene.RowsAsync();

        await scene.RestartOffAsync(reason);

        Assert.Equal((false, false, false, "none"), await TitleAsync(scene, seed, "13"));
        // The stored holding is ignored on read.
        Assert.Equal((false, false, false, "none"), await TitleAsync(scene, seed, "800032"));
        Assert.Equal(Unavailable, await scene.RefusedAsync(HttpMethod.Post, "/requests", ArrOffSeed.Movie("13"), seed.Jane));
        Assert.Equal(Unavailable, await scene.RefusedAsync(HttpMethod.Post, $"/requests/{seed.Pending}/approve", new { version = await seed.VersionAsync(seed.Pending) }));
        Assert.Equal(Unavailable, await scene.RefusedAsync(HttpMethod.Post, $"/requests/{seed.Failed}/retry"));
        Assert.Equal(MediaRequestStatus.Approved, await scene.Services.GetRequiredService<IRequestService>().ResendAsync(seed.Approved, Ct));

        var requests = await scene.Services.GetRequiredService<RequestSync>().RunAsync(Ct);
        var holdings = await scene.Services.GetRequiredService<HoldingsSync>().RunAsync(Ct);
        Assert.Equal((0, 0, 0, 0, 0), (requests.Resent, requests.Available, requests.Failed, requests.Checked, requests.InstancesFailed.Count));
        Assert.Equal((0, 0, 0, 0, 0), (holdings.InstancesSynced.Count, holdings.InstancesFailed.Count, holdings.Inserted, holdings.Updated, holdings.Deleted));

        Assert.Equal(rows, await scene.RowsAsync());
        var listed = (await scene.GetAsync("/requests?scope=all"))["items"]!.AsArray().ToDictionary(i => i!["id"]!.GetValue<Guid>(), i => (string)i!["status"]!);
        Assert.Equal((4, "pending", "approved", "failed", "sent"),
            (listed.Count, listed[seed.Pending], listed[seed.Approved], listed[seed.Failed], listed[seed.Sent]));
        Assert.Empty(scene.Arr.Log);
    }
}
