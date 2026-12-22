using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The fixture request backend <c>bookshop</c> end to end over the API (plan <c>m8-ext-requests-managers</c>, acceptance
/// criterion "Fixture request backend", decisions 4, 7 and 16): <c>bookdb</c> titles of <c>Fixtures.Library</c> become
/// requestable, requests are approved and sent through the addon, queue and holdings reach the title and the create flow,
/// advanced fields and a failing shop answer their codes. Both providers.
/// </summary>
public sealed class RequestBackendTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Movie(string key) => new { kind = "movie", catalogueId = "bookdb:" + key, is4K = false };

    private static object Show(string key, params int[] seasons) => new { kind = "show", catalogueId = "bookdb:" + key, is4K = false, seasons };

    private static (string? State, double? Progress) Standard(JsonNode view) =>
        (view["availability"]!["standard"]!["state"]!.GetValue<string>(), view["availability"]!["standard"]!["progress"]?.GetValue<double>());

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_bookdb_title_is_requested_approved_and_sent_through_bookshop_and_its_download_and_holdings_reach_the_title(DatabaseKind kind)
    {
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres);
        var shop = await host.BookshopAsync();
        var jane = await host.UserAsync("jane");

        var title = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Get, "/discover/movie/bookdb:pocket-guide", userId: jane));
        Assert.Equal((true, true), (title["requestable"]!.GetValue<bool>(), title["rights"]!["hasDefaultTarget"]!.GetValue<bool>()));

        var pending = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Post, "/requests", Movie("pocket-guide"), jane));
        Assert.Equal("pending", pending["status"]!.GetValue<string>());
        Assert.False((await host.CountersAsync()).ContainsKey("bookshop-send"));
        var id = pending["id"]!.GetValue<Guid>();
        var sent = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Post, $"/requests/{id}/approve", new { version = pending["version"]!.GetValue<long>() }));

        Assert.Equal("sent", sent["status"]!.GetValue<string>());
        var row = await host.RequestRowAsync(id);
        Assert.Equal((MediaRequestStatus.Sent, (Guid?)shop, "b-1"), (row.Status, row.ServiceId, row.ExternalEntryKey));
        Assert.Equal(1, (await host.CountersAsync())["bookshop-send"]);
        var seen = (await host.StoreAsync("last:bookshop-send"))!;
        Assert.Equal((id, shop, "movie", "bookdb", "pocket-guide", "standard", ServiceFixtureHost.Shelf, jane, "jane"),
            (seen["RequestId"]!.GetValue<Guid>(), seen["ServiceId"]!.GetValue<Guid>(), seen["ContentKind"]!.GetValue<string>(),
                seen["CatalogueProviderId"]!.GetValue<string>(), seen["CatalogueKey"]!.GetValue<string>(), seen["Quality"]!.GetValue<string>(),
                seen["TargetSettingsJson"]!.GetValue<string>(), seen["UserId"]!.GetValue<Guid>(), seen["UserName"]!.GetValue<string>()));
        Assert.Equal("""[{"entryKey":"b-1","contentKind":"movie","catalogueProviderId":"bookdb","catalogueKey":"pocket-guide","state":"incomplete"}]""",
            (await host.StoreAsync("bookshop:entries"))!.ToJsonString());

        // The shop downloads every known entry at 42 %: the request and the title show it after the request sync.
        await host.StateAsync(new { progress = 0.42 });
        var sync = await host.RequestSync.RunAsync(Ct);
        Assert.Equal((0, 0, 0, 0), (sync.Available, sync.Failed, sync.Checked, sync.InstancesFailed.Count));
        var mine = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Get, $"/requests/{id}", userId: jane));
        Assert.Equal(("sent", 0.42), (mine["status"]!.GetValue<string>(), mine["progress"]!.GetValue<double>()));
        Assert.Equal(("downloading", (double?)0.42),
            Standard(await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Get, "/discover/movie/bookdb:pocket-guide", userId: jane))));

        // The shop holds season 1 of Harbour Tales: after the holdings sync the title is requested and a request is a duplicate.
        await host.StateAsync(new
        {
            progress = (double?)null,
            holdings = new[] { new { entryKey = "b-9", contentKind = "series", catalogueIds = new Dictionary<string, string> { ["bookdb"] = "harbour" }, qualityKey = "standard", heldSeasons = new[] { 1 } } },
        });
        var holdings = await host.HoldingsSync.RunAsync(Ct);
        Assert.Equal((1, shop, 0), (holdings.Inserted, Assert.Single(holdings.InstancesSynced), holdings.InstancesFailed.Count));
        await using (var db = await host.ContextAsync())
        {
            var stored = await db.ExternalHoldings.AsNoTracking().SingleAsync(Ct);
            var ids = await db.ExternalHoldingCatalogueIds.AsNoTracking().Where(c => c.HoldingId == stored.Id).Select(c => c.Provider + ":" + c.Key).ToListAsync(Ct);
            Assert.Equal((shop, "b-9", "series", "standard", "1", "bookdb:harbour"),
                (stored.ServiceId, stored.ExternalEntryKey, stored.ContentKind, stored.QualityKey, string.Join(',', stored.HeldSeasons!), Assert.Single(ids)));
        }
        var harbour = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Get, "/discover/show/bookdb:harbour", userId: jane));
        Assert.Equal(("requested", (double?)null), Standard(harbour));
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.Duplicate),
            await ServiceFixtureHost.ProblemAsync(await host.SendAsync(HttpMethod.Post, "/requests", Show("harbour", 1), jane)));
        await using (var db = await host.ContextAsync())
            Assert.Equal(1, await db.MediaRequests.CountAsync(Ct));
        Assert.Equal(1, (await host.CountersAsync())["bookshop-send"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Advanced_fields_answer_400_and_a_failing_shop_marks_the_request_failed_with_its_prefixed_code(DatabaseKind kind)
    {
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres);
        var shop = await host.BookshopAsync();
        var jane = await host.UserAsync("jane");

        foreach (var advanced in new object[]
        {
            new { kind = "movie", catalogueId = "bookdb:pocket-guide", is4K = false, qualityProfileId = 6 },
            new { kind = "movie", catalogueId = "bookdb:pocket-guide", is4K = false, rootFolderPath = "/books" },
            new { kind = "movie", catalogueId = "bookdb:pocket-guide", is4K = false, tags = new[] { 3 } },
        })
        {
            Assert.Equal((HttpStatusCode.BadRequest, RequestErrors.AdvancedUnsupported),
                await ServiceFixtureHost.ProblemAsync(await host.SendAsync(HttpMethod.Post, "/requests", advanced)));
        }
        await using (var db = await host.ContextAsync())
            Assert.Equal(0, await db.MediaRequests.CountAsync(Ct));
        var options = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Get, "/requests/options?kind=movie&is4K=false"));
        var option = Assert.Single(options["targets"]!.AsArray())!;
        Assert.Equal((0, 0, 0), (option["qualityProfiles"]!.AsArray().Count, option["rootFolders"]!.AsArray().Count, option["availableTags"]!.AsArray().Count));

        await host.SwitchAsync("shop-down");
        var pending = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Post, "/requests", Show("long-road", 1, 2), jane));
        var id = pending["id"]!.GetValue<Guid>();
        var failed = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Post, $"/requests/{id}/approve", new { version = pending["version"]!.GetValue<long>() }));

        Assert.Equal(("failed", "org.example.full.shop_down"), (failed["status"]!.GetValue<string>(), failed["failureCode"]!.GetValue<string>()));
        var row = await host.RequestRowAsync(id);
        Assert.Equal((MediaRequestStatus.Failed, "org.example.full.shop_down", (string?)null), (row.Status, row.FailureCode, row.ExternalEntryKey));
        Assert.Equal(1, (await host.CountersAsync())["bookshop-send"]);
        var seen = (await host.StoreAsync("last:bookshop-send"))!;
        Assert.Equal((shop, "series", "long-road", "[1,2]"),
            (seen["ServiceId"]!.GetValue<Guid>(), seen["ContentKind"]!.GetValue<string>(), seen["CatalogueKey"]!.GetValue<string>(), seen["Seasons"]!.ToJsonString()));
        Assert.Null(await host.StoreAsync("bookshop:entries"));
        Assert.Equal([id.ToString("D")], (await host.NoticesAsync(RequestErrors.SendFailedNotice)).Select(n => n.Scope));
        Assert.Empty(await host.NoticesAsync("addon.handler_failed"));
    }
}
