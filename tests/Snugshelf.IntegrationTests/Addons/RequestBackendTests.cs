using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.Integrations.Registries;
using Snugshelf.Integrations.Sync;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The fixture request backend <c>bookshop</c> end to end over the API (plan <c>m8-ext-requests-managers</c>, acceptance
/// criterion "Fixture request backend", decisions 4, 7 and 16): <c>bookdb</c> titles of <c>Fixtures.Library</c> become
/// requestable, requests are approved and sent through the addon, queue and holdings reach the title and the create flow,
/// advanced fields and a failing shop answer their codes. Both providers.
/// </summary>
public sealed class RequestBackendTests(PostgresFixture postgres)
{
    private const string HandlerFailed = "addon.handler_failed";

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

    private static async Task<(IRequestBackend Backend, ServiceRecord Service)> ShopAsync(ServiceFixtureHost host, Guid shop)
    {
        await using var db = await host.ContextAsync();
        var row = await db.ExternalServices.AsNoTracking().SingleAsync(s => s.Id == shop, Ct);
        return (host.Services.GetRequiredService<IRequestBackends>().For(ServiceFixtureHost.FullId, ServiceFixtureHost.Bookshop)!, ServiceRecords.Of(row));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Each_bookshop_member_answers_below_its_time_limit_and_counts_as_not_answering_at_it(DatabaseKind kind)
    {
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres, advancedBookshop: true);
        var (backend, service) = await ShopAsync(host, await host.BookshopAsync());
        await host.StateAsync(new
        {
            progress = 0.5,
            holdings = new[] { new { entryKey = "b-9", contentKind = "movie", catalogueIds = new Dictionary<string, string> { ["bookdb"] = "harbour" }, qualityKey = "standard" } },
        });
        var context = new RequestSendContext
        {
            RequestId = Guid.NewGuid(), ContentKind = "movie", CatalogueProviderId = "bookdb", CatalogueKey = "pocket-guide",
            AlternateIds = new Dictionary<string, string>(), Quality = "standard", Service = service, TargetSettingsJson = ServiceFixtureHost.Shelf,
            UserId = Guid.NewGuid(), UserName = "jane",
        };
        var query = RequestEntryQuery.Of("b-1", "movie", null);
        (string Member, int Seconds, string Answer, Func<CancellationToken, Task<string?>> Call)[] members =
        [
            ("bookshop.send", 120, "b-1", async ct => await backend.SendAsync(context, ct) is var sent && sent.Success ? sent.EntryKey : sent.Code),
            ("bookshop.entry-states", 120, "Incomplete", async ct =>
                await backend.GetEntryStatesAsync(service, [query], ct) is { IsOk: true } states ? states.Value![query].ToString() : HandlerFailed),
            ("bookshop.queue", 120, "b-1", async ct =>
                await backend.GetQueueAsync(service, ["b-1"], ct) is var queue && queue.IsOk ? Assert.Single(queue.Value!).EntryKey : queue.Code),
            ("bookshop.holdings", 120, "b-9", async ct =>
                await backend.ListHoldingsAsync(service, ct) is var held && held.IsOk ? Assert.Single(held.Value!).EntryKey : held.Code),
            ("bookshop.advanced-options", 15, "Paperback", async ct =>
                await backend.GetAdvancedOptionsAsync(service, "movie", ct) is { IsOk: true } options ? Assert.Single(options.Value!.Profiles).Name : HandlerFailed),
        ];

        foreach (var (member, seconds, answer, call) in members)
            Assert.Equal((member, answer, HandlerFailed, true), await NamedAsync(member, host.LimitAsync(member, seconds, call)));

        var webhook = await host.LimitAsync("bookshop.webhook", 10, async ct =>
        {
            await backend.HandleWebhookAsync(service, new ServiceWebhook(new byte[] { 1 }, "application/json"), ct);
            return (await host.CountersAsync()).GetValueOrDefault("bookshop-webhook");
        });
        Assert.Equal((1, 1, true), webhook);
        Assert.Equal(1, (await host.CountersAsync())["bookshop-webhook"]);
        Assert.Equal(ServiceFixtureHost.FullId, Assert.Single(await host.WaitForNoticesAsync(HandlerFailed)).Scope);

        static async Task<(string, string?, string?, bool)> NamedAsync(string member, Task<(string? Late, string? AtLimit, bool Cancelled)> run)
        {
            var (late, atLimit, cancelled) = await run;
            return (member, late, atLimit, cancelled);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_second_approval_waits_for_a_send_that_takes_a_minute_and_is_sent_after_it(DatabaseKind kind)
    {
        WaitSignalingJobLock? locks = null;
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres, s => locks = TestHost.SignalLockWaits(s));
        var shop = await host.BookshopAsync();
        var first = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Post, "/requests", Show("long-road", 1), await host.UserAsync("jane")));
        var second = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Post, "/requests", Show("long-road", 2), await host.UserAsync("tom")));
        Task<HttpResponseMessage> ApproveAsync(JsonNode request) =>
            host.SendAsync(HttpMethod.Post, $"/requests/{request["id"]!.GetValue<Guid>()}/approve", new { version = request["version"]!.GetValue<long>() });
        await host.ModeAsync("bookshop.send", "after:61");

        var sending = ApproveAsync(first);
        await host.Clock.WaitedForAsync(TimeSpan.FromSeconds(61));
        var waiting = ApproveAsync(second);
        await locks!.WaitingAsync(JobLockKeys.RequestSend(shop, CatalogueId.FromStored("bookdb", "long-road"))).WaitAsync(ItemHost.Wait, Ct);
        host.Clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal((false, false), (sending.IsCompleted, waiting.IsCompleted));
        Assert.Equal(MediaRequestStatus.Pending, (await host.RequestRowAsync(second["id"]!.GetValue<Guid>())).Status);
        await host.NoModesAsync();
        host.Clock.Advance(TimeSpan.FromSeconds(1));

        foreach (var approval in new[] { sending, waiting })
        {
            var sent = await ServiceFixtureHost.JsonAsync(await approval.WaitAsync(ItemHost.Wait, Ct));
            Assert.Equal("sent", sent["status"]!.GetValue<string>());
            var row = await host.RequestRowAsync(sent["id"]!.GetValue<Guid>());
            Assert.Equal((MediaRequestStatus.Sent, (Guid?)shop, "b-1"), (row.Status, row.ServiceId, row.ExternalEntryKey));
        }
        Assert.Equal(2, (await host.CountersAsync())["bookshop-send"]);
        Assert.Empty(await host.NoticesAsync(HandlerFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_host_shutdown_cancels_a_waiting_call_without_a_notice(DatabaseKind kind)
    {
        var poll = TimeSpan.FromMinutes(47);
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres, s => s.Configure<ArrLibrarySyncOptions>(o => o.PollInterval = poll));
        await host.BookshopAsync();
        await host.ModeAsync("bookshop.holdings", "after:4321");
        var timer = host.Services.GetRequiredService<HoldingsSyncService>();
        var runs = 0;
        timer.RunCompleted += _ => runs++;
        await host.Clock.WaitedForAsync(poll);
        host.Clock.Advance(poll);
        await host.Clock.WaitedForAsync(TimeSpan.FromSeconds(4321));

        await host.RestartAsync();

        Assert.Equal((TaskStatus.RanToCompletion, 0), (timer.ExecuteTask!.Status, runs));
        Assert.Empty(await host.NoticesAsync(HandlerFailed));
    }

    private sealed record Refusal(HttpStatusCode Status, string? Code, string? Title, string? Detail, string? Errors);

    private static async Task<Refusal> RefusedAsync(ServiceFixtureHost host, string path, object body, string language)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1" + path) { Content = AddonFixtures.Json(body) };
        request.Headers.Authorization = TestAuth.Admin(host.Host.AdminId);
        request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await host.Host.Client.SendAsync(request, Ct);
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
        var errors = problem["errors"]?.AsObject().Select(e => $"{e.Key}: {e.Value!.GetValue<string>()}");
        return new Refusal(response.StatusCode, problem["code"]?.GetValue<string>(), problem["title"]?.GetValue<string>(), problem["detail"]?.GetValue<string>(),
            errors is null ? null : string.Join('|', errors));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_refused_override_answers_the_addon_text_as_detail_and_at_its_field_in_german_and_english(DatabaseKind kind)
    {
        const string invalid = "org.example.full.overrides_invalid";
        await using var host = await ServiceFixtureHost.StartAsync(kind, postgres, advancedBookshop: true);
        await host.BookshopAsync();
        object With(int? qualityProfileId = null, string? rootFolderPath = null, int[]? tags = null) =>
            new { kind = "movie", catalogueId = "bookdb:pocket-guide", is4K = false, qualityProfileId, rootFolderPath, tags };
        static Refusal Expected(string code, string title, string field, string text) => new(HttpStatusCode.BadRequest, code, title, text, $"{field}: {text}");

        // The variant with its argument.
        Assert.Equal(Expected(invalid, "The bookshop has no such profile.", "qualityProfileId", "The bookshop knows the profiles 1 to 3."),
            await RefusedAsync(host, "/requests", With(qualityProfileId: 9), "en"));
        Assert.Equal(Expected(invalid, "The bookshop has no such profile.", "qualityProfileId", "Der Buchladen kennt die Profile 1 bis 3."),
            await RefusedAsync(host, "/requests", With(qualityProfileId: 9), "de"));
        // A variant without a text, and one whose text needs an argument the addon left out: the text of the code.
        foreach (var (body, title, field) in new[]
        {
            (With(rootFolderPath: "/other"), "The bookshop has no such shelf.", "rootFolderPath"),
            (With(tags: [3, 4]), "The bookshop takes one tag.", "tags"),
        })
        {
            Assert.Equal(Expected(invalid, title, field, "The bookshop does not take this choice."), await RefusedAsync(host, "/requests", body, "en"));
            Assert.Equal(Expected(invalid, title, field, "Der Buchladen nimmt diese Auswahl nicht an."), await RefusedAsync(host, "/requests", body, "de"));
        }
        // A code without a text: the English message.
        foreach (var language in new[] { "en", "de" })
        {
            Assert.Equal(Expected("org.example.full.tags_empty", "The bookshop needs at least one tag.", "tags", "The bookshop needs at least one tag."),
                await RefusedAsync(host, "/requests", With(tags: []), language));
        }

        var pending = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Post, "/requests", Movie("pocket-guide"), await host.UserAsync("jane")));
        var approve = $"/requests/{pending["id"]!.GetValue<Guid>()}/approve";
        var version = pending["version"]!.GetValue<long>();
        Assert.Equal(Expected(invalid, "The bookshop has no such profile.", "qualityProfileId", "Der Buchladen kennt die Profile 1 bis 3."),
            await RefusedAsync(host, approve, new { version, qualityProfileId = 0 }, "de"));

        // A refusal the guard makes keeps the core text and names no field.
        await host.ModeAsync("bookshop.validate-overrides", "badKey");
        var failed = await RefusedAsync(host, approve, new { version, qualityProfileId = 1 }, "en");
        Assert.Equal((HttpStatusCode.BadRequest, HandlerFailed, (string?)null), (failed.Status, failed.Code, failed.Errors));
        await host.NoModesAsync();

        var sent = await ServiceFixtureHost.JsonAsync(await host.SendAsync(HttpMethod.Post, approve, new { version, qualityProfileId = 3, rootFolderPath = "/books", tags = new[] { 3 } }));
        Assert.Equal("sent", sent["status"]!.GetValue<string>());
        Assert.Equal("""{"qualityProfileId":3,"rootFolderPath":"/books","tags":[3]}""",
            JsonNode.Parse((await host.RequestRowAsync(pending["id"]!.GetValue<Guid>())).TargetSettings!)!.ToJsonString());
    }
}
