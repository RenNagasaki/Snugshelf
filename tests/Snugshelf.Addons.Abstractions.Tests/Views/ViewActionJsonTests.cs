using System.Text.Json;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.Abstractions.Tests.Views;

public sealed class ViewActionJsonTests
{
    private static readonly CallAction WatchedOn = new()
    {
        Operation = "setItemState",
        Method = "PUT",
        Url = "/api/v1/items/0193a1/state",
        Body = ValueMap.Of(("watched", true)),
    };

    public static TheoryData<ViewAction, string> Actions() => new()
    {
        { new NavigateAction { Route = "search" }, """{"type":"navigate","route":"search"}""" },
        { new NavigateAction { Route = new BindingPath("view.route"), Replace = true }, """{"type":"navigate","route":{"$bind":"view.route"},"replace":true}""" },
        { new PresentAction { Route = "item/0193a1/recommend" }, """{"type":"present","route":"item/0193a1/recommend"}""" },
        { new BackAction(), """{"type":"back"}""" },
        { WatchedOn, """{"type":"call","operation":"setItemState","method":"PUT","url":"/api/v1/items/0193a1/state","body":{"watched":true}}""" },
        {
            new CallAction { Operation = "keepItem", Method = "POST", Url = "/api/v1/items/0193a1/keep", Then = new RefreshThen { Sections = ["actions"] } },
            """{"type":"call","operation":"keepItem","method":"POST","url":"/api/v1/items/0193a1/keep","then":{"type":"refresh","sections":["actions"]}}"""
        },
        {
            new CallAction { Operation = "getSurprise", Method = "GET", Url = "/api/v1/surprise", Then = new NavigateThen { Route = new BindingPath("view.route") } },
            """{"type":"call","operation":"getSurprise","method":"GET","url":"/api/v1/surprise","then":{"type":"navigate","route":{"$bind":"view.route"}}}"""
        },
        {
            new CallAction { Operation = "deletePlaylist", Method = "DELETE", Url = "/api/v1/playlists/p1", Then = new ReplaceThen { Route = "playlists" } },
            """{"type":"call","operation":"deletePlaylist","method":"DELETE","url":"/api/v1/playlists/p1","then":{"type":"replace","route":"playlists"}}"""
        },
        {
            new CallAction { Operation = "cancelRequest", Method = "POST", Url = "/api/v1/requests/r1/cancel", Then = new BackThen() },
            """{"type":"call","operation":"cancelRequest","method":"POST","url":"/api/v1/requests/r1/cancel","then":{"type":"back"}}"""
        },
        {
            new CallAction { Operation = "markAllNotificationsRead", Method = "POST", Url = "/api/v1/notifications/read", Then = new ToastThen { Text = "Done" } },
            """{"type":"call","operation":"markAllNotificationsRead","method":"POST","url":"/api/v1/notifications/read","then":{"type":"toast","text":"Done"}}"""
        },
        {
            new ToggleAction { Bind = "userState.watched", On = WatchedOn, Off = WatchedOn with { Body = ValueMap.Of(("watched", false)) } },
            """{"type":"toggle","bind":"userState.watched","on":{"type":"call","operation":"setItemState","method":"PUT","url":"/api/v1/items/0193a1/state","body":{"watched":true}},"off":{"type":"call","operation":"setItemState","method":"PUT","url":"/api/v1/items/0193a1/state","body":{"watched":false}}}"""
        },
        {
            new SubmitAction { Operation = "updateOwnUser", Method = "PATCH", Url = "/api/v1/users/me", Then = new BackThen() },
            """{"type":"submit","operation":"updateOwnUser","method":"PATCH","url":"/api/v1/users/me","then":{"type":"back"}}"""
        },
        {
            new EngineAction { Engine = "video-player", Params = ValueMap.Of(("itemId", new BindingPath("id")), ("resume", true)) },
            """{"type":"engine","engine":"video-player","params":{"itemId":{"$bind":"id"},"resume":true}}"""
        },
        { new EngineAction { Engine = "device-code-sign-in" }, """{"type":"engine","engine":"device-code-sign-in","params":{}}""" },
        { new OpenUrlAction { Url = "https://example.org/source" }, """{"type":"openUrl","url":"https://example.org/source"}""" },
        { new HandoffAction { Url = "https://example.org/w", Label = "Continue on another device" }, """{"type":"handoff","url":"https://example.org/w","label":"Continue on another device"}""" },
        { new RefreshAction(), """{"type":"refresh"}""" },
        { new RefreshAction { Sections = ["mine", "others"] }, """{"type":"refresh","sections":["mine","others"]}""" },
        {
            new CallAction
            {
                Operation = "deleteCollection",
                Method = "DELETE",
                Url = "/api/v1/collections/c1",
                Confirm = new ActionConfirm { Title = "Delete?", Message = "This cannot be undone.", ConfirmLabel = "Delete", Destructive = true },
            },
            """{"type":"call","operation":"deleteCollection","method":"DELETE","url":"/api/v1/collections/c1","confirm":{"title":"Delete?","message":"This cannot be undone.","confirmLabel":"Delete","destructive":true}}"""
        },
    };

    [Theory]
    [MemberData(nameof(Actions))]
    public void An_action_is_written_with_its_discriminator_and_read_back(ViewAction action, string json)
    {
        var written = JsonSerializer.Serialize(action, ViewJson.Options);
        var read = JsonSerializer.Deserialize<ViewAction>(json, ViewJson.Options)!;

        Assert.Equal((json, action.GetType(), json), (written, read.GetType(), JsonSerializer.Serialize(read, ViewJson.Options)));
    }

    [Fact]
    public void The_discriminator_may_follow_other_members_on_read() =>
        Assert.IsType<NavigateAction>(JsonSerializer.Deserialize<ViewAction>("""{"route":"search","type":"navigate"}""", ViewJson.Options));

    [Theory]
    [InlineData("""{"type":"script","code":"x"}""")]
    [InlineData("""{"route":"search"}""")]
    [InlineData("""{"type":"call","operation":"a","method":"GET"}""")]
    [InlineData("""{"type":"toggle","bind":"userState.watched","on":{"type":"navigate","route":"x"},"off":{"type":"back"}}""")]
    [InlineData("""{"type":"call","operation":"a","method":"GET","url":"/api/v1/a","then":{"type":"reload"}}""")]
    [InlineData("""{"type":"call","operation":"a","method":"GET","url":"/items"}""")]
    public void An_action_outside_the_closed_set_is_refused(string json) =>
        Assert.Throws<JsonException>(() => ViewJson.Deserialize<ViewAction>(json));

    [Theory]
    [InlineData("/items/1")]
    [InlineData("https://evil.example.org/api/v1/items")]
    [InlineData("")]
    public void A_call_url_outside_api_v1_is_refused(string url)
    {
        Assert.Throws<ArgumentException>(() => new CallAction { Operation = "getItem", Method = "GET", Url = url });
        Assert.Throws<ArgumentException>(() => new SubmitAction { Operation = "updateOwnUser", Method = "PATCH", Url = url });
    }

    [Fact]
    public void A_call_url_may_be_a_binding_inside_templates() =>
        Assert.IsType<Binding>(new CallAction { Operation = "getItem", Method = "GET", Url = new BindingPath("view.url") }.Url);

    [Theory]
    [InlineData("get")]
    [InlineData("HEAD")]
    [InlineData("")]
    public void A_method_outside_the_http_verbs_is_refused(string method) =>
        Assert.Throws<ArgumentException>(() => new CallAction { Operation = "getItem", Method = method, Url = "/api/v1/items/1" });

    [Fact]
    public void A_route_is_a_string_or_a_binding()
    {
        Assert.Throws<ArgumentException>(() => new NavigateAction { Route = 5 });
        Assert.Throws<ArgumentException>(() => new NavigateAction { Route = "" });
    }
}
