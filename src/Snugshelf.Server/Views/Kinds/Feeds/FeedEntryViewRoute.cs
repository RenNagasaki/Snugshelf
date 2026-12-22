using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Integrations.Feeds.Follows;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Enrichment;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Kinds.Feeds;

/// <summary>
/// <c>feed-entry/{entryId}</c> (decisions 14 and 19 of plan m8-ext-import-feeds): the page of one feed entry, reachable
/// while its source is followed by the caller in a library the caller sees (else 404), also for an entry the source no
/// longer lists. <c>detailHeader</c> (title, source, publish time, thumbnail) and an <c>actionBar</c> with the Play
/// <c>engine</c> action and the watched toggle (<c>setFeedEntryState</c>). The play target is asked once per build
/// (<c>getFeedEntryPlayTarget</c>); without one (gone, the addon not available, a failed call) the action is left out and
/// an <c>emptyState</c> says why. Both sections carry the <c>FeedEntryView</c> with <c>getViewSection</c> as their source
/// (no public operation answers one entry); every section is also stale on <c>addons-changed</c>.
/// </summary>
public sealed class FeedEntryViewRoute(IFeedFollowService feeds, ViewModels models, IServerTexts texts) : IViewRoute
{
    public const string HeaderSection = "header";
    public const string ActionsSection = "actions";
    public const string UnplayableSection = "unplayable";

    public string Pattern => "feed-entry/{entryId:guid}";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await EntryAsync(request, cancellationToken).ConfigureAwait(false) is not { } entry)
            return null;
        var target = await feeds.GetPlayTargetAsync(request.Viewer, entry.Id, cancellationToken).ConfigureAwait(false);
        var play = PlayAction(target);
        var sections = new List<ViewSection> { Header(request, entry), Actions(request, entry, play) };
        if (play is null)
            sections.Add(Unplayable(request, target));
        return ViewDispatch.StaleOnAddons(request.Document(entry.Title, ViewKind.Page, sections));
    }

    public async Task<ViewSection?> BuildSectionAsync(ViewRequest request, string sectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (sectionId != HeaderSection)
            return (await BuildAsync(request, cancellationToken).ConfigureAwait(false))?.Sections.FirstOrDefault(s => s.Id == sectionId);
        return await EntryAsync(request, cancellationToken).ConfigureAwait(false) is { } entry ? ViewDispatch.StaleOnAddons(Header(request, entry)) : null;
    }

    private async Task<FeedEntryView?> EntryAsync(ViewRequest request, CancellationToken cancellationToken) =>
        (await feeds.GetEntryAsync(request.Viewer, request.Id("entryId"), cancellationToken).ConfigureAwait(false)).Value;

    private string Text(ViewRequest request, string key) => texts.Format(request.Language, key);

    private SectionData Data(ViewRequest request, FeedEntryView entry, string sectionId) =>
        models.Single(EnrichedModels.FeedEntryView, entry,
            SourceLink.For("getViewSection", SourceLink.WithQuery($"views/sections/{sectionId}", SourceLink.Query(("route", request.Route.Value)))));

    private ViewSection Header(ViewRequest request, FeedEntryView entry) =>
        ViewBlocks.Section(
            HeaderSection,
            new Block
            {
                Type = "detailHeader",
                V = 1,
                Props = ValueMap.Of(
                    ("title", PropValue.Bind("title")),
                    ("subtitle", PropValue.Bind("sourceTitle")),
                    ("meta", PropValue.Bind("labels.relative")),
                    ("poster", PropValue.Bind("view.poster"))),
            },
            data: Data(request, entry, HeaderSection));

    private ViewSection Actions(ViewRequest request, FeedEntryView entry, EngineAction? play)
    {
        var buttons = new List<Block>();
        if (play is not null)
            buttons.Add(ViewBlocks.Button(Text(request, TextKeys.ViewPlay), play, icon: "play", style: "primary"));
        var url = SourceLink.Api($"feeds/entries/{entry.Id}/state");
        CallAction Set(bool watched) => new() { Operation = "setFeedEntryState", Method = "PUT", Url = url, Body = ValueMap.Of(("watched", watched)) };
        buttons.Add(ViewBlocks.Button(Text(request, TextKeys.ViewItemsWatched), new ToggleAction { Bind = "watched", On = Set(true), Off = Set(false) }, icon: "check"));
        return ViewBlocks.Section(
            ActionsSection,
            new Block { Type = "actionBar", V = 1, Children = buttons },
            data: Data(request, entry, ActionsSection),
            focus: SectionFocus.Initial);
    }

    private ViewSection Unplayable(ViewRequest request, FeedResult<FeedPlayTargetView> target)
    {
        var reason = target.Status switch
        {
            StatusCodes.Status409Conflict => TextKeys.FeedsPlayUnavailable,
            StatusCodes.Status404NotFound => TextKeys.FeedsPlayGone,
            _ => TextKeys.FeedsPlayFailed,
        };
        return ViewBlocks.Section(UnplayableSection, ViewBlocks.EmptyState(Text(request, TextKeys.FeedsUnplayable), Text(request, reason)));
    }

    /// <summary>
    /// The engine action of a play target, <c>null</c> without one, with a repeated parameter name or when a parameter
    /// would read back as a binding (a top-level object with <c>$bind</c>).
    /// </summary>
    private static EngineAction? PlayAction(FeedResult<FeedPlayTargetView> target)
    {
        if (target.Value is not { } value || value.Parameters.ValueKind != JsonValueKind.Object)
            return null;
        var parameters = new List<KeyValuePair<string, PropValue>>();
        foreach (var property in value.Parameters.EnumerateObject())
        {
            var node = JsonNode.Parse(property.Value.GetRawText());
            if ((node is JsonObject obj && obj.ContainsKey(Binding.Member)) || parameters.Exists(p => p.Key == property.Name))
                return null;
            parameters.Add(new(property.Name, PropValue.Literal(node)));
        }
        return new EngineAction { Engine = value.Engine, Params = new ValueMap(parameters) };
    }
}
