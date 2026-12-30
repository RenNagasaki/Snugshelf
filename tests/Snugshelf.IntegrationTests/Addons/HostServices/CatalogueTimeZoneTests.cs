using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Addons.HostServices;

/// <summary><c>CatalogueListQuery.TimeZone</c> (contract 1.9.0) as the Library fixture's provider <c>bookdb</c> reports it.</summary>
public sealed class CatalogueTimeZoneTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_catalogue_list_gets_the_zone_of_the_server(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library);
        await using var host = await AddonFixtures.StartAsync(db, null, ("Server:TimeZone", "America/New_York"));

        var before = await ZoneAsync(host);
        await ListAsync(host);
        var configured = await ZoneAsync(host);
        host.Host.Services.GetRequiredService<SnugshelfSettings>().Server.TimeZone = "Asia/Tokyo";
        await ListAsync(host);

        Assert.Equal((null, "America/New_York", "Asia/Tokyo"), (before, configured, await ZoneAsync(host)));
    }

    private static async Task ListAsync(ItemHost host)
    {
        using var response = await host.SendAsync(HttpMethod.Get, "/discover?provider=bookdb&list=new-books");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<string?> ZoneAsync(ItemHost host) =>
        (await host.ReadAsync<JsonObject>(await host.AddonAsync(HttpMethod.Get, AddonFixture.Library.Id, "list-query")))["timeZone"]?.GetValue<string>();
}
