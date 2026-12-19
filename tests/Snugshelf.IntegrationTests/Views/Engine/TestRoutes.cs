using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.IntegrationTests.Views.Engine;

/// <summary>
/// <c>test/guard/{id}</c>: a section with a valid source and a valid call, a section whose source is no operation, a
/// button whose call uses the wrong method, a button with an unknown operation, a hand-off to a WebUI path and an engine button with a WebUI fallback.
/// </summary>
internal sealed class GuardTestRoute(ViewModels models) : IViewRoute
{
    public const string HandoffPath = "/settings/devices";

    public string Pattern => "test/guard/{id:guid}";

    public Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        var id = request.Id();
        var state = $"/api/v1/items/{id}/state";
        var actions = new Block
        {
            Type = "actionBar",
            V = 1,
            Children =
            [
                ViewBlocks.Button("Good", new CallAction { Operation = "setItemState", Method = "PUT", Url = state, Body = ValueMap.Of(("watched", true)) }),
                ViewBlocks.Button("Wrong method", new CallAction { Operation = "setItemState", Method = "DELETE", Url = state }),
                ViewBlocks.Button("Unknown operation", new CallAction { Operation = "launchRocket", Method = "POST", Url = "/api/v1/rockets" }),
                ViewBlocks.Button("Web", new HandoffAction { Url = HandoffPath, Label = "Open in the browser" }),
                ViewBlocks.Button("Listen", new EngineAction { Engine = "audio-player", Params = ValueMap.Of(("itemId", id.ToString())) }.WebUrl($"/item/{id}")),
            ],
        };
        var header = ViewBlocks.Section("header", ViewBlocks.Text(PropValue.Bind("title")),
            data: models.Single("ItemRef", new { id, title = "Arrival" }, SourceLink.For("getItem", $"items/{id}")));
        var broken = ViewBlocks.Section("broken", ViewBlocks.Text(PropValue.Bind("title")),
            data: models.Single("ItemRef", new { id, title = "Arrival" }, SourceLink.For("getItem", $"items/{id}/nothing")));
        var renamed = ViewBlocks.Section("renamed", ViewBlocks.Text(PropValue.Bind("title")),
            data: models.Single("ItemRef", new { id, title = "Arrival" }, SourceLink.For("getItemChildren", $"items/{id}")));
        return Task.FromResult<ViewDocument?>(request.Document("Guard", ViewKind.Page, [header, broken, renamed, ViewBlocks.Section("actions", actions)]));
    }
}
