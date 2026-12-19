using System.Globalization;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Core.LiveTv;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>livetv/guide</c> (VIEWS.md 8.2): the <c>guideGrid</c> of every visible channel from the start of the current half
/// hour for <see cref="Window"/>, each channel starting the <c>live-player</c> engine. 404 like <c>livetv</c>. Source:
/// <c>getGuide</c> with <c>from</c> and <c>to</c>; stale on <c>channel</c>.
/// </summary>
public sealed class LiveTvGuideViewRoute(ILiveTvChannels channels, ViewModels models, TimeProvider time, IServerTexts texts) : IViewRoute
{
    public const string Route = "livetv/guide";
    public const string GuideSection = "guide";

    public static readonly TimeSpan Window = TimeSpan.FromHours(6);

    public string Pattern => Route;

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var options = await channels.OptionsAsync(request.Viewer, cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var from = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute < 30 ? 0 : 30, 0, TimeSpan.Zero);
        var to = from + Window;
        var guide = await channels.GuideAsync(request.Viewer, from, to, null, cancellationToken).ConfigureAwait(false);
        var list = guide.Value ?? [];
        if (list.Count == 0 && !options.CanCreateChannels)
            return null;
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);

        var tile = new Block
        {
            Type = "channelTile",
            V = 1,
            Props = ValueMap.Of(("logo", PropValue.Bind("view.poster")), ("name", PropValue.Bind("name"))),
            Action = LiveTvViewRoute.PlayAction(PropValue.Bind("id")),
        };
        var url = SourceLink.WithQuery("guide", SourceLink.Query(("from", Iso(from)), ("to", Iso(to))));
        var section = ViewBlocks.Section(
            GuideSection,
            ViewBlocks.ListOf("guideGrid", tile, ValueMap.Of(("from", Iso(from)), ("to", Iso(to)))),
            data: models.List(nameof(GuideChannel), list, SourceLink.For("getGuide", url)),
            staleOn: [ClientEventTypes.Channel],
            empty: ViewBlocks.EmptyState(Text(TextKeys.OtherLiveTvEmpty)));
        return request.Document(Text(TextKeys.OtherLiveTvGuide), ViewKind.Page, [section],
            [ViewBlocks.Button(Text(TextKeys.OtherLiveTvChannelList), new NavigateAction { Route = LiveTvViewRoute.Route })]);
    }

    private static string Iso(DateTimeOffset value) => value.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
