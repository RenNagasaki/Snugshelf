using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Core.LiveTv;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>livetv</c> (VIEWS.md 8.2, LIVE_TV.md): the channel list as a grid of <c>channelTile</c>s with the program on now,
/// each starting the <c>live-player</c> engine with its <c>channelId</c>; the toolbar opens the guide and, for users who
/// may create channels or edit one, "Manage channels". 404 when the user sees no channel and may create none (like the
/// Live TV root entry). Source: <c>listChannels</c> (the now program per channel is in its answer); stale on <c>channel</c>.
/// </summary>
public sealed class LiveTvViewRoute(ILiveTvChannels channels, ViewModels models, IServerTexts texts) : IViewRoute
{
    public const string Route = "livetv";
    public const string ChannelsSection = "channels";

    public string Pattern => Route;

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var list = await channels.ListAsync(request.Viewer, cancellationToken).ConfigureAwait(false);
        var options = await channels.OptionsAsync(request.Viewer, cancellationToken).ConfigureAwait(false);
        if (list.Count == 0 && !options.CanCreateChannels)
            return null;
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);
        var manage = options.CanCreateChannels || list.Any(c => c.CanEdit);

        var tile = new Block
        {
            Type = "channelTile",
            V = 1,
            Props = ValueMap.Of(("logo", PropValue.Bind("view.poster")), ("name", PropValue.Bind("name")), ("program", PropValue.Bind("now.title"))),
            Action = PlayAction(PropValue.Bind("id")),
        };
        var empty = manage
            ? ViewBlocks.EmptyState(Text(TextKeys.OtherLiveTvEmpty), action: new NavigateAction { Route = LiveTvChannelsViewRoute.Route }, actionLabel: Text(TextKeys.OtherLiveTvManage))
            : ViewBlocks.EmptyState(Text(TextKeys.OtherLiveTvEmpty));
        var section = ViewBlocks.Section(
            ChannelsSection,
            ViewBlocks.ListOf("posterGrid", tile),
            data: models.List(nameof(ChannelSummary), list, SourceLink.For("listChannels", "channels")),
            staleOn: [ClientEventTypes.Channel],
            empty: empty);

        var toolbar = new List<Block> { ViewBlocks.Button(Text(TextKeys.OtherLiveTvGuide), new NavigateAction { Route = LiveTvGuideViewRoute.Route }) };
        if (manage)
            toolbar.Add(ViewBlocks.Button(Text(TextKeys.OtherLiveTvManage), new NavigateAction { Route = LiveTvChannelsViewRoute.Route }));
        return request.Document(Text(TextKeys.OtherLiveTvChannelList), ViewKind.Page, [section], toolbar);
    }

    /// <summary>The hand-over to the <c>live-player</c> engine (VIEWS.md 6.3).</summary>
    internal static EngineAction PlayAction(PropValue channelId) =>
        new() { Engine = ViewEngines.LivePlayer, Params = ValueMap.Of(("channelId", channelId)) };
}
