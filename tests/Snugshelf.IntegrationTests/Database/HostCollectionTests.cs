using System.Net;
using System.Runtime.CompilerServices;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Database;

/// <summary>
/// A disposed host must be garbage: one test process starts more than a thousand hosts, and a host kept alive by a
/// timer or a static registration costs several MB each (the OOM kill of the CI job test:server:pg18).
/// </summary>
public sealed class HostCollectionTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_stopped_host_is_collected(DatabaseKind kind)
    {
        WeakReference services;
        // Disposed before the check, as at the end of every test: the Npgsql pool of the test database refers to
        // the host until TestDatabase.Dispose clears it.
        using (var db = await TestDatabase.CreateAsync(kind, postgres, Ct))
            services = await ServeOnceAndDisposeAsync(db);

        Assert.True(await Collectability.IsCollectedAsync(services, Ct), "something still references the disposed host");
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_stopped_host_with_a_loaded_addon_is_collected(DatabaseKind kind)
    {
        WeakReference services;
        using (var db = await TestDatabase.CreateAsync(kind, postgres, Ct))
        {
            await AddonFixtures.InstallAsync(db, AddonFixture.Full);
            services = await ServeAddonOnceAndDisposeAsync(db);
        }

        Assert.True(await Collectability.IsCollectedAsync(services, Ct), "something still references the disposed host");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> ServeAddonOnceAndDisposeAsync(TestDatabase db)
    {
        var host = await db.StartHostAsync(s => s.AddTestAuth(), Ct);
        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
        using (var client = host.CreateClient())
        using (var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/addons/org.example.full/admin/ping"))
        {
            request.Headers.Authorization = TestAuth.Admin(Guid.CreateVersion7());
            using var response = await client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        var services = new WeakReference(host.Services);
        await host.DisposeAsync();
        return services;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> ServeOnceAndDisposeAsync(TestDatabase db)
    {
        var host = await db.StartHostAsync(Ct);
        Assert.Equal(ExitCodes.Ok, host.ExitCode);
        using (var client = host.CreateClient())
        using (var response = await client.GetAsync(new Uri("/api/v1/system/info", UriKind.Relative), Ct))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var services = new WeakReference(host.Services);
        await host.DisposeAsync();
        return services;
    }
}
