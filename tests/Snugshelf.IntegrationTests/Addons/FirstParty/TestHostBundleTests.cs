using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Tests.Shared.FirstParty;

namespace Snugshelf.IntegrationTests.Addons.FirstParty;

/// <summary>The bundle every <see cref="TestHost"/> starts with, a test's own list and the opt-out (<see cref="TestFirstPartyBundle"/>).</summary>
public sealed class TestHostBundleTests(PostgresFixture postgres)
{
    private static readonly TestFirstPartyBundle Fixture = new([AddonFixturePaths.FirstParty]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_host_without_own_services_has_the_default_bundle(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await using var host = await db.StartHostAsync(Ct);

        Assert.Same(TestFirstPartyBundle.Default, host.Services.GetRequiredService<IFirstPartyBundle>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_listed_addon_is_loaded_and_the_opt_out_leaves_it_missing(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);

        var listed = await AddonFixtures.StartAsync(db, s => s.UseFirstPartyBundle(Fixture));
        Assert.Equal("1.0.0", await FirstPartyHost.PingAsync(listed));
        Assert.Equal(["snugshelf.fixture:loaded"], await FirstPartyRowsAsync(listed));
        await listed.StopAsync();

        var empty = await AddonFixtures.StartAsync(db, s => s.UseFirstPartyBundle(TestFirstPartyBundle.Empty));
        Assert.Null(await FirstPartyHost.PingAsync(empty));
        Assert.Equal(["snugshelf.fixture:missing"], await FirstPartyRowsAsync(empty));
        await empty.StopAsync();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_opt_out_installs_nothing_on_a_fresh_database(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);

        var host = await AddonFixtures.StartAsync(db, s => s.UseFirstPartyBundle(TestFirstPartyBundle.Empty));

        Assert.Empty(await FirstPartyRowsAsync(host));
        await host.StopAsync();
    }

    private static async Task<IReadOnlyList<string>> FirstPartyRowsAsync(ItemHost host)
    {
        using var response = await host.SendAsync(HttpMethod.Get, "/addons");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return [.. document.RootElement.GetProperty("addons").EnumerateArray()
            .Where(a => a.GetProperty("firstParty").GetBoolean())
            .Select(a => $"{a.GetProperty("id").GetString()}:{a.GetProperty("status").GetString()}")];
    }
}
