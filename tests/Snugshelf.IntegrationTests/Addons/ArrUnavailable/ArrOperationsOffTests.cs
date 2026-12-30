using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Addons.YouTubeUnavailable;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Addons.ArrUnavailable;

/// <summary>
/// The operations of the bundled <c>snugshelf.arr</c>, its webhook, <c>arrKind</c> and "Delete data" while the addon is
/// disabled or refused at the start. Both providers.
/// </summary>
public sealed class ArrOperationsOffTests(PostgresFixture postgres)
{
    private static readonly (HttpStatusCode, string?) NotFound = (HttpStatusCode.NotFound, "addon.not_found");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<(string Name, string? ArrKind, bool Available)>> LibrariesAsync(ArrOffScene scene) =>
        [.. (await scene.GetAsync("/libraries")).AsArray().Select(l => ((string)l!["name"]!, (string?)l["arrKind"], (bool)l["typeAvailable"]!)).OrderBy(l => l.Item1, StringComparer.Ordinal)];

    [Theory]
    [InlineData(DatabaseKind.Postgres, NotLoaded.Disabled)]
    [InlineData(DatabaseKind.Postgres, NotLoaded.Failed)]
    [InlineData(DatabaseKind.Sqlite, NotLoaded.Disabled)]
    [InlineData(DatabaseKind.Sqlite, NotLoaded.Failed)]
    public async Task Off_at_the_start_every_operation_answers_404_and_the_webhook_still_checks_its_secret(DatabaseKind kind, NotLoaded reason)
    {
        await using var scene = await ArrOffScene.StartAsync(kind, postgres);
        await ArrOffSeed.AddAsync(scene);
        var rows = await scene.RowsAsync();
        var instance = scene.Radarr.Instance.Id;
        Guid target;
        await using (var db = await scene.Host.ContextAsync())
            target = await db.ExternalServiceTargets.Where(t => t.ServiceId == instance).Select(t => t.Id).SingleAsync(Ct);
        var body = new { kind = "radarr", name = "Changed", baseUrl = "http://changed.test", apiKey = "changed" };
        var targetBody = new { name = "Changed", isDefault = false, qualityProfileId = 9, rootFolderPath = "/movies", version = 1 };

        await scene.RestartOffAsync(reason);

        foreach (var (method, url, input) in new (HttpMethod, string, object?)[]
                 {
                     (HttpMethod.Get, "/integrations/arr", null),
                     (HttpMethod.Get, $"/integrations/arr/{instance}", null),
                     (HttpMethod.Post, "/integrations/arr", body),
                     (HttpMethod.Put, $"/integrations/arr/{instance}", body),
                     (HttpMethod.Delete, $"/integrations/arr/{instance}", null),
                     (HttpMethod.Post, $"/integrations/arr/{instance}/test", null),
                     (HttpMethod.Post, $"/integrations/arr/{instance}/webhook-secret", null),
                     (HttpMethod.Get, "/integrations/arr/libraries", null),
                     (HttpMethod.Post, $"/integrations/arr/{instance}/targets", targetBody),
                     (HttpMethod.Put, $"/integrations/arr/targets/{target}", targetBody),
                     (HttpMethod.Delete, $"/integrations/arr/targets/{target}", null),
                 })
        {
            Assert.Equal((method, url, NotFound), (method, url, await scene.RefusedAsync(method, url, input)));
        }
        foreach (var service in new[] { scene.Radarr, scene.Sonarr })
        {
            Assert.Equal((HttpStatusCode.Unauthorized, "arr.webhook_unauthorized"), await scene.HookAsync(service, "wrong"));
            Assert.Equal(NotFound, await scene.HookAsync(service, service.WebhookSecret,
                new { eventType = "Download", movie = new { folderPath = "/movies/Paper Lanterns (2020)" } }));
        }
        Assert.Equal(rows, await scene.RowsAsync());
        Assert.Empty(scene.Arr.Log);
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, NotLoaded.Disabled)]
    [InlineData(DatabaseKind.Postgres, NotLoaded.Failed)]
    [InlineData(DatabaseKind.Sqlite, NotLoaded.Disabled)]
    [InlineData(DatabaseKind.Sqlite, NotLoaded.Failed)]
    public async Task Off_at_the_start_libraries_keep_their_arrKind(DatabaseKind kind, NotLoaded reason)
    {
        await using var scene = await ArrOffScene.StartAsync(kind, postgres);
        Assert.Equal([("Movies", "radarr", true), ("Shows", "sonarr", true)], await LibrariesAsync(scene));

        await scene.RestartOffAsync(reason);

        Assert.Equal([("Movies", "radarr", true), ("Shows", "sonarr", true)], await LibrariesAsync(scene));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Delete_data_of_the_disabled_bundled_addon_is_refused_and_changes_no_row(DatabaseKind kind)
    {
        await using var scene = await ArrOffScene.StartAsync(kind, postgres);
        var seed = await ArrOffSeed.AddAsync(scene);
        await scene.RestartOffAsync(NotLoaded.Disabled);
        var rows = await scene.RowsAsync();
        var files = scene.FilesOnDisk();

        Assert.Equal((HttpStatusCode.Conflict, "addon.first_party"),
            await scene.RefusedAsync(HttpMethod.Post, $"/addons/{AddonFixtures.ArrId}/delete-data", new { password = "any password" }));

        // 2 services, 2 targets, 3 holdings with 4 catalogue ids, 1 duty, 4 requests.
        Assert.Equal(16, rows.Count);
        Assert.Equal(rows, await scene.RowsAsync());
        Assert.Equal((0, (string?)null), await seed.DutyAsync());
        Assert.Equal(AddonStatus.Disabled, (await AddonFixtures.StateAsync(scene.Host.Db, AddonFixtures.ArrId)).Status);
        await using var db = await scene.Host.ContextAsync();
        Assert.False(await db.Jobs.AnyAsync(j => j.Kind == JobKinds.AddonDeleteData, Ct));
        Assert.Equal(files, scene.FilesOnDisk());
    }
}
