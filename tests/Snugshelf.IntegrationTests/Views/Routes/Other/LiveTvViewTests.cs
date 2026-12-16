using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views.Engine;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Routes.Other;
using static Snugshelf.IntegrationTests.Views.Routes.Other.OtherJson;

namespace Snugshelf.IntegrationTests.Views.Routes.Other;

/// <summary>
/// <c>livetv</c>, <c>livetv/guide</c>, <c>livetv/channels</c>, the channel editor and the schedule form (VIEWS.md 8.2,
/// plan T11): kit rules, the live-player hand-over, who gets the editors. Both providers.
/// </summary>
public sealed class LiveTvViewTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A channel of the admin that every user sees (no rating check pending).</summary>
    private static async Task<ChannelView> CreateChannelAsync(ViewScene scene, string name = "Kino")
    {
        var channel = await scene.Host.ReadAsync<ChannelView>(await scene.Host.SendAsync(HttpMethod.Post, "/channels", new
        {
            name,
            visibility = "allUsers",
            playback = "default",
            profileKey = "1080p",
            subtitleRule = "off",
            timeZone = "UTC",
        }), HttpStatusCode.Created);
        await using var db = await scene.Host.ContextAsync();
        await db.Channels.Where(c => c.Id == channel.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.RatingStale, false), Ct);
        return channel;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_live_tv_route_passes_the_kit_for_the_owner(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var channel = await CreateChannelAsync(scene);

        var list = await scene.Kit.AssertRouteAsync("livetv", scene.Admin);
        var grid = Section(list[KitCatalogue.Full], "channels");
        Assert.Equal("ChannelSummary", Text(grid["data"]!["model"]));
        Assert.Equal("/api/v1/channels", Text(grid["data"]!["source"]!["url"]));
        Assert.Equal(channel.Id.ToString(), Text(grid["data"]!["items"]![0]!["id"]));
        var tile = grid["block"]!["item"]!;
        Assert.Equal("channelTile", Text(tile["type"]));
        Assert.Equal("live-player", Text(tile["action"]!["engine"]));
        Assert.Equal("id", Text(tile["action"]!["params"]!["channelId"]!["$bind"]));
        Assert.Equal(["livetv/guide", "livetv/channels"], list[KitCatalogue.Full]["toolbar"]!.AsArray().Select(b => Text(b!["action"]!["route"])));
        Assert.Empty(Actions(list[KitCatalogue.Primitive], "engine"));
        Assert.Equal("live-player", Text(Section(list[KitCatalogue.Tv], "channels")["block"]!["item"]!["action"]!["engine"]));

        var guide = await scene.Kit.AssertRouteAsync("livetv/guide", scene.Admin);
        var source = Text(Section(guide[KitCatalogue.Full], "guide")["data"]!["source"]!["url"]);
        Assert.Equal("/api/v1/guide?from=2026-12-13T20%3A00%3A00Z&to=2026-12-14T02%3A00%3A00Z", source);

        var manage = await scene.Kit.AssertRouteAsync("livetv/channels", scene.Admin);
        Assert.Equal(["channels", "new"], SectionIds(manage[KitCatalogue.Full]));
        var channels = Section(manage[KitCatalogue.Full], "channels");
        Assert.Equal(("ChannelSummary", "listChannels", "/api/v1/channels"),
            (Text(channels["data"]!["model"]), Text(channels["data"]!["source"]!["operation"]), Text(channels["data"]!["source"]!["url"])));
        var entry = channels["data"]!["items"]![0]!;
        Assert.Equal(("Kino", $"livetv/channels/{channel.Id}", $"/api/v1/channels/{channel.Id}"),
            (Text(entry["labels"]!["title"]).Split(' ', 2)[1], Text(entry["view"]!["route"]), Text(entry["view"]!["actions"]!["delete"]!["url"])));
        var edit = Assert.Single(Actions(manage[KitCatalogue.Full], "navigate"));
        Assert.Equal("view.route", Text(edit["route"]!["$bind"]));
        var delete = Assert.Single(Actions(manage[KitCatalogue.Full], "call"));
        Assert.Equal(("deleteChannel", "DELETE", "view.actions.delete.url"), (Text(delete["operation"]), Text(delete["method"]), Text(delete["url"]!["$bind"])));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"title":"Sender löschen","confirmLabel":"Sender jetzt löschen","destructive":true}"""), delete["confirm"]));
        var create = Assert.Single(Actions(manage[KitCatalogue.Full], "submit"));
        Assert.Equal(("createChannel", "POST", "/api/v1/channels"), (Text(create["operation"]), Text(create["method"]), Text(create["url"])));

        var editor = await scene.Kit.AssertRouteAsync(ChannelEditorViewRoute.RouteOf(channel.Id), scene.Admin);
        var form = Section(editor[KitCatalogue.Full], ChannelEditorViewRoute.FormSection)["block"]!;
        Assert.Equal("form", Text(editor[KitCatalogue.Full]["kind"]));
        Assert.Equal(("updateChannel", "PATCH", $"/api/v1/channels/{channel.Id}"), (Text(form["action"]!["operation"]), Text(form["action"]!["method"]), Text(form["action"]!["url"])));
        var values = form["props"]!["values"]!;
        Assert.Equal(channel.Version, values["version"]!.GetValue<long>());
        Assert.Equal("Kino", Text(values["name"]));
        Assert.Equal("allUsers", Text(values["visibility"]));
        Assert.Contains("allUsers", Blocks(form).Single(b => b["props"]?["name"]?.ToString() == "visibility")["props"]!["options"]!.AsArray().Select(o => o!["value"]!.ToString()));

        var schedule = await scene.Kit.AssertRouteAsync(ChannelScheduleViewRoute.RouteOf(channel.Id), scene.Admin);
        var scheduleForm = Section(schedule[KitCatalogue.Full], ChannelScheduleViewRoute.ScheduleSection)["block"]!;
        Assert.Equal("replaceChannelSchedule", Text(scheduleForm["action"]!["operation"]));
        Assert.Empty(scheduleForm["props"]!["values"]!["blocks"]!.AsArray());
        Assert.Equal("http://localhost/livetv/channels/" + channel.Id + "/schedule",
            Text(Assert.Single(Actions(schedule[KitCatalogue.Tv], "handoff"))["url"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Managed_channels_offer_edit_and_delete_only_on_channels_the_viewer_may_edit(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var shared = await CreateChannelAsync(scene, "Kino");
        var own = await CreateChannelAsync(scene, "Serien");
        await using (var db = await scene.Host.ContextAsync())
            await db.Channels.Where(c => c.Id == own.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.OwnerUserId, scene.User.Id), Ct);

        var manage = (await scene.Kit.AssertRouteAsync("livetv/channels", scene.User))[KitCatalogue.Full];
        Assert.Equal(["channels"], SectionIds(manage));
        var entries = Section(manage, "channels")["data"]!["items"]!.AsArray().ToDictionary(e => Text(e!["id"]), e => e!);
        Assert.Equal(2, entries.Count);
        Assert.Null(entries[shared.Id.ToString()]["view"]!["route"]);
        Assert.Null(entries[shared.Id.ToString()]["view"]!["actions"]);
        Assert.Equal(($"livetv/channels/{own.Id}", $"/api/v1/channels/{own.Id}"),
            (Text(entries[own.Id.ToString()]["view"]!["route"]), Text(entries[own.Id.ToString()]["view"]!["actions"]!["delete"]!["url"])));

        using (var deleted = await scene.Host.SendAsync(HttpMethod.Delete, $"/channels/{own.Id}", null, scene.User.Id))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var gone = await scene.Kit.SendAsync("livetv/channels", KitCatalogue.Full, scene.User.Auth);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_viewer_without_the_right_to_edit_gets_404_for_the_editors(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var channel = await CreateChannelAsync(scene);

        var list = await scene.Kit.AssertRouteAsync("livetv", scene.User);
        Assert.Equal(channel.Id.ToString(), Text(Section(list[KitCatalogue.Full], "channels")["data"]!["items"]![0]!["id"]));
        Assert.Equal(["livetv/guide"], list[KitCatalogue.Full]["toolbar"]!.AsArray().Select(b => Text(b!["action"]!["route"])));

        foreach (var route in new[] { ChannelEditorViewRoute.RouteOf(channel.Id), ChannelScheduleViewRoute.RouteOf(channel.Id), "livetv/channels" })
        {
            using var response = await scene.Kit.SendAsync(route, KitCatalogue.Full, scene.User.Auth);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(ViewErrors.NotFound, JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["code"]!.GetValue<string>());
        }
        using var unknown = await scene.Kit.SendAsync(ChannelEditorViewRoute.RouteOf(Guid.CreateVersion7()), KitCatalogue.Full, scene.Admin.Auth);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Live_tv_answers_404_to_a_user_who_sees_no_channel_and_may_create_none(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        foreach (var route in new[] { "livetv", "livetv/guide" })
        {
            using var response = await scene.Kit.SendAsync(route, KitCatalogue.Full, scene.User.Auth);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        var empty = await scene.Kit.AssertRouteAsync("livetv", scene.Admin);
        var channels = Section(empty[KitCatalogue.Full], "channels");
        Assert.Equal("emptyState", Text(channels["empty"]!["type"]));
        Assert.Equal("livetv/channels", Text(channels["empty"]!["action"]!["route"]));
    }
}
