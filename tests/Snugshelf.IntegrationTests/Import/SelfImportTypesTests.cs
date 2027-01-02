using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Import.SelfImport;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Import.Plex;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Import;

/// <summary>
/// <c>listSelfImportTypes</c> (<c>GET /self-import/types</c>): the available types with the self-import capability for every
/// signed-in user, following an addon that is disabled, off at the start or enabled again; empty without any. Both providers.
/// </summary>
public sealed class SelfImportTypesTests(PostgresFixture postgres)
{
    private const string Route = "/self-import/types";

    private static readonly SelfImportTypeView Plex = new(PlexSeams.Type, PlexSeams.AddonId, "types.plex");

    private static readonly SelfImportTypeView Full = new("org.example.full:fullimport", "org.example.full", "importSources.fullimport");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<SelfImportTypeView>> TypesAsync(ItemHost host, Guid? userId = null) =>
        await host.ReadAsync<List<SelfImportTypeView>>(await host.SendAsync(HttpMethod.Get, Route, userId: userId));

    private static async Task SetEnabledAsync(ItemHost host, string addonId, bool enabled)
    {
        using var response = await host.SendAsync(HttpMethod.Put, $"/addons/{addonId}/enabled", new { enabled });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_signed_in_user_gets_the_types_with_the_capability_and_no_other_type(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await using var host = await AddonFixtures.StartAsync(db, null, ("Import:TestSource", "true"));
        var user = await host.AddUserAsync();

        var sources = await host.ReadAsync<JsonArray>(await host.SendAsync(HttpMethod.Get, "/import/source-types"));
        Assert.Equal(["test", Plex.Type, Full.Type], sources.Select(t => (string)t!["type"]!));
        Assert.Equal([Plex, Full], await TypesAsync(host));
        Assert.Equal([Plex, Full], await TypesAsync(host, user));

        var body = await host.ReadAsync<JsonArray>(await host.SendAsync(HttpMethod.Get, Route, userId: user));
        Assert.Equal("""{"type":"plex","addonId":"snugshelf.plex","labelKey":"types.plex"}""", body[0]!.ToJsonString());

        using var anonymous = await host.Client.GetAsync("/api/v1" + Route, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_list_follows_the_addon_and_is_empty_without_any_type(DatabaseKind kind)
    {
        var first = await ItemHost.StartAsync(kind, postgres);
        var user = await first.AddUserAsync();
        Assert.Equal([Plex], await TypesAsync(first, user));

        await SetEnabledAsync(first, PlexSeams.AddonId, false);
        Assert.Empty(await TypesAsync(first, user));
        await SetEnabledAsync(first, PlexSeams.AddonId, true);
        Assert.Equal([Plex], await TypesAsync(first, user));

        await SetEnabledAsync(first, PlexSeams.AddonId, false);
        var off = await first.RestartAsync();
        Assert.Empty(await TypesAsync(off, user));

        await SetEnabledAsync(off, PlexSeams.AddonId, true);
        await using var on = await off.RestartAsync();
        Assert.Equal([Plex], await TypesAsync(on, user));
    }
}
