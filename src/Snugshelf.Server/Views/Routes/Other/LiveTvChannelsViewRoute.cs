using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.LiveTv;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Enrichment;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>livetv/channels</c> (VIEWS.md 8.2, "Sender verwalten"): the channels over <c>listChannels</c> (<c>ChannelSummary</c>,
/// number and name in <c>labels.title</c>); "Edit" opens the channel editor through <c>view.route</c> and "Delete"
/// calls <c>view.actions.delete</c> (<c>deleteChannel</c>, confirmed), both present only on channels the caller may edit
/// (owners, admins); for users who may create channels (<c>ChannelAccess.CanCreate</c>) the form of a new channel
/// (<c>createChannel</c>). 404 for a user who may do neither. Sources: <c>listChannels</c>, <c>getLiveTvOptions</c>; stale on
/// <c>channel</c>.
/// </summary>
public sealed class LiveTvChannelsViewRoute(ILiveTvChannels channels, ViewModels models, IServerTexts texts) : IViewRoute
{
    public const string Route = "livetv/channels";
    public const string ChannelsSection = "channels";
    public const string NewSection = "new";

    public string Pattern => Route;

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var list = await channels.ListAsync(request.Viewer, cancellationToken).ConfigureAwait(false);
        var options = await channels.OptionsAsync(request.Viewer, cancellationToken).ConfigureAwait(false);
        if (!list.Any(c => c.CanEdit) && !options.CanCreateChannels)
            return null;
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);

        var model = EnrichedModels.ChannelSummary;
        var row = OtherBlocks.BoundRow("labels.title", "now.title",
            ViewBlocks.Button(Text(TextKeys.OtherChannelsEdit), new NavigateAction { Route = PropValue.Bind(ViewBlocks.RouteBinding) }, style: "secondary"),
            ViewBlocks.Button(Text(TextKeys.OtherChannelDelete),
                EntryActions.Call(model, ModelActions.Delete, OtherBlocks.Refresh(ChannelsSection),
                    OtherBlocks.Destructive(Text(TextKeys.OtherChannelDelete), Text(TextKeys.OtherChannelDeleteConfirm))),
                style: "destructive"));
        var sections = new List<ViewSection>
        {
            ViewBlocks.Section(ChannelsSection,
                ViewBlocks.ListOf("list", row),
                Text(TextKeys.OtherLiveTvManage),
                data: models.List(model, list, SourceLink.For("listChannels", "channels")),
                staleOn: [ClientEventTypes.Channel],
                empty: ViewBlocks.EmptyState(Text(TextKeys.OtherChannelsEmpty))),
        };

        if (options.CanCreateChannels && options.Profiles.Count > 0)
        {
            var form = OtherBlocks.Form(
                [
                    OtherBlocks.Field("textField", "name", Text(TextKeys.OtherChannelName), required: true, maxLength: 200),
                    ChannelFields.Visibility(texts, language),
                    ChannelFields.Playback(texts, language),
                    ChannelFields.Profile("profileKey", Text(TextKeys.OtherChannelProfile), options.Profiles, null),
                    ChannelFields.SubtitleRule(texts, language),
                ],
                new JsonObject
                {
                    ["name"] = "",
                    ["visibility"] = ViewBlocks.ApiName(ChannelVisibility.Private),
                    ["playback"] = ViewBlocks.ApiName(ChannelPlayback.Default),
                    ["profileKey"] = options.Profiles[0].Key,
                    ["subtitleRule"] = ViewBlocks.ApiName(ChannelSubtitleRule.Off),
                },
                OtherBlocks.Submit("createChannel", "POST", "channels", OtherBlocks.Refresh(ChannelsSection)),
                Text(TextKeys.OtherChannelCreate));
            sections.Add(ViewBlocks.Section(NewSection, form, Text(TextKeys.OtherChannelCreate)));
        }

        return request.Document(Text(TextKeys.OtherLiveTvManage), ViewKind.Page, sections,
            [ViewBlocks.Button(Text(TextKeys.OtherLiveTvChannelList), new NavigateAction { Route = LiveTvViewRoute.Route })]);
    }
}
