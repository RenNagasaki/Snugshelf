using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Requests;
using Snugshelf.Metadata.Discover;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Enrichment;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Views.Routes.Browse;

/// <summary>
/// <c>discover</c> (VIEWS.md 8.2): a <c>searchField</c> and one <c>hubRow</c> per Discover list of the active catalogue
/// providers (<see cref="DiscoverRows.ForDiscoverAsync"/>), quality state through the enrichment; the toolbar opens
/// <c>requests</c>. Only with an active catalogue provider (404 otherwise, like the missing root entry).
/// </summary>
public sealed class DiscoverViewRoute(DiscoverRows rows, ViewFeatures features, IServerTexts texts) : IViewRoute
{
    public const string Route = "discover";

    public string Pattern => Route;

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!await features.CatalogueAsync(cancellationToken).ConfigureAwait(false))
            return null;
        var language = request.Language;
        var sections = new List<ViewSection> { SearchViewRoute.Field(texts, language, null) };
        var groups = await rows.ForDiscoverAsync(cancellationToken).ConfigureAwait(false);
        var lists = await rows.BuildAsync(request.Viewer, language, groups, withGroup: true, cancellationToken).ConfigureAwait(false);
        sections.AddRange(lists);
        if (lists.Count == 0)
            sections.Add(BrowseBlocks.EmptySection("unavailable", ViewBlocks.EmptyState(texts.Format(language, TextKeys.BrowseDiscoverUnavailable))));
        var toolbar = ViewBlocks.Button(texts.Format(language, TextKeys.BrowseRequestsTitle), new NavigateAction { Route = RequestsViewRoute.Route });
        return request.Document(texts.Format(language, TextKeys.BrowseDiscoverTitle), ViewKind.Page, sections, [toolbar]);
    }
}

/// <summary>The kind and catalogue id of a Discover route, <c>null</c> when malformed (D166).</summary>
internal static class DiscoverRouteValues
{
    public static (DiscoverKind Kind, CatalogueId CatalogueId)? Parse(DiscoverService discover, ViewRequest request, string idName)
    {
        var kind = request.Values["kind"];
        if (kind is not ("movie" or "show") || !discover.TryParseTitle(kind, request.Values[idName], out var discoverKind, out var id))
            return null;
        return (discoverKind, id);
    }
}

/// <summary>
/// <c>discover/{kind}/{catalogueId}</c> (VIEWS.md 8.2): <c>detailHeader</c> over <c>discoverTitleDetails</c>, an
/// <c>actionBar</c> over <c>discoverTitle</c> (request sheet, to-watch toggle via <c>addWish</c>/<c>removeWish</c>, the
/// first trailer as <c>trailer-embed</c> with its YouTube page, withdrawing an own pending or failed request), the seasons
/// of a show with their availability and the cast; the request action only for a requestable title (D169 (5)). An unknown
/// title or an unknown kind answers 404; the catalogue provider down an empty state.
/// </summary>
public sealed class DiscoverTitleViewRoute(DiscoverService discover, IRequestService requests, ViewFeatures features, ViewModels models, IServerTexts texts)
    : IViewRoute
{
    public const string HeaderSection = "header";
    public const string ActionsSection = "actions";
    public const string SeasonsSection = "seasons";
    public const string CastSection = "cast";

    public string Pattern => "discover/{kind}/{catalogueId}";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (DiscoverRouteValues.Parse(discover, request, "catalogueId") is not { } parsed || !await features.CatalogueAsync(cancellationToken).ConfigureAwait(false))
            return null;
        var (kind, catalogueId) = parsed;
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);
        var title = await discover.TitleAsync(request.Viewer, request.IsAdmin, kind, catalogueId, cancellationToken).ConfigureAwait(false);
        var details = await discover.DetailsAsync(request.Viewer, kind, catalogueId, cancellationToken).ConfigureAwait(false);
        if (title.Status == StatusCodes.Status404NotFound || details.Status == StatusCodes.Status404NotFound)
            return null;
        if (title.Value is not { } view || details.Value is not { } info)
            return request.Document(null, ViewKind.Page, [BrowseBlocks.EmptySection("unavailable", ViewBlocks.EmptyState(Text(TextKeys.BrowseTitleUnavailable)))]);

        var api = $"discover/{request.Values["kind"]}/{catalogueId}";
        var sections = new List<ViewSection>
        {
            ViewBlocks.Section(
                HeaderSection,
                new Block
                {
                    Type = "detailHeader",
                    V = 1,
                    Props = ValueMap.Of(
                        ("title", PropValue.Bind("title")),
                        ("subtitle", PropValue.Bind("labels.availability")),
                        ("meta", PropValue.Bind("labels.meta")),
                        ("overview", PropValue.Bind("overview")),
                        ("poster", PropValue.Bind("view.poster")),
                        ("backdrop", PropValue.Bind("view.backdrop"))),
                },
                data: models.Single("DiscoverDetailsView", info, SourceLink.For("discoverTitleDetails", api + "/details")),
                staleOn: [ClientEventTypes.RequestChanged, ClientEventTypes.LibraryChanged]),
        };

        var buttons = new List<Block>();
        if (RequestableTitles.CanRequest(view.Rights, view.Requestable))
            buttons.Add(ViewBlocks.Button(Text(TextKeys.BrowseTitleRequest), new PresentAction { Route = api + "/request" }, style: "primary"));
        var wish = ValueMap.Of(("kind", request.Values["kind"]), ("catalogueId", catalogueId.ToString()));
        buttons.Add(ViewBlocks.Button(Text(TextKeys.BrowseTitleWatchlist), new ToggleAction
        {
            Bind = "watchlist",
            On = new CallAction { Operation = "addWish", Method = "PUT", Url = SourceLink.Api("discover/watchlist"), Body = wish },
            Off = new CallAction { Operation = "removeWish", Method = "DELETE", Url = SourceLink.Api($"discover/watchlist/{request.Values["kind"]}/{catalogueId}") },
        }));
        if (info.Trailers.FirstOrDefault() is { } trailer)
        {
            var play = new EngineAction { Engine = ViewEngines.TrailerEmbed, Params = ValueMap.Of(("videoKey", trailer.Key), ("site", "youtube")) }
                .WebUrl(ExternalLinks.YouTubeWatch(trailer.Key));
            buttons.Add(ViewBlocks.Button(Text(TextKeys.BrowseTitleTrailer), play, icon: "play"));
        }
        var own = await OwnRequests.AllAsync(requests, request.UserId, request.IsAdmin, cancellationToken).ConfigureAwait(false);
        foreach (var open in own.Where(r => r.Kind == kind && r.CatalogueId == catalogueId && RequestEnricher.CanCancel(own: true, r.Status, adminCapable: false)))
        {
            // The action bar's data is the one DiscoverTitleView, which holds no RequestView entry to bind view.actions.cancel
            // to; the URL is the cancelRequest path of the entry, the rule is the enricher's.
            var withdraw = new CallAction
            {
                Operation = "cancelRequest",
                Method = "DELETE",
                Url = SourceLink.Api($"requests/{open.Id}"),
                Confirm = new ActionConfirm
                {
                    Title = Text(TextKeys.BrowseTitleWithdraw),
                    Message = texts.Format(language, TextKeys.BrowseTitleWithdrawQuestion, new Dictionary<string, object?> { ["title"] = view.Title }),
                    ConfirmLabel = Text(TextKeys.BrowseTitleWithdrawConfirm),
                    Destructive = true,
                },
                Then = new RefreshThen { Sections = [HeaderSection, ActionsSection, SeasonsSection] },
            };
            buttons.Add(ViewBlocks.Button(Text(TextKeys.BrowseTitleWithdraw), withdraw, style: "destructive"));
        }
        sections.Add(ViewBlocks.Section(
            ActionsSection,
            new Block { Type = "actionBar", V = 1, Children = buttons },
            data: models.Single("DiscoverTitleView", view, SourceLink.For("discoverTitle", api)),
            staleOn: [ClientEventTypes.RequestChanged, ClientEventTypes.ItemState],
            focus: SectionFocus.Initial));

        if (kind == DiscoverKind.Show && view.Seasons.Count > 0)
        {
            var season = new Block
            {
                Type = "stack",
                V = 1,
                Props = ValueMap.Of(("axis", "vertical")),
                Children = [ViewBlocks.Text(PropValue.Bind("name"), "body"), ViewBlocks.Text(PropValue.Bind("labels.availability"), "secondary"),
                    ViewBlocks.Text(PropValue.Bind("labels.subtitle"), "caption")],
            };
            sections.Add(ViewBlocks.Section(SeasonsSection, ViewBlocks.ListOf("list", season), Text(TextKeys.BrowseTitleSeasons),
                models.List("DiscoverSeasonView", view.Seasons, SourceLink.For("discoverTitle", api)),
                [ClientEventTypes.RequestChanged, ClientEventTypes.LibraryChanged]));
        }
        if (info.Cast.Count > 0)
        {
            sections.Add(ViewBlocks.Section(CastSection, new Block { Type = "castRow", V = 1 }, Text(TextKeys.BrowseTitleCast),
                models.List("DiscoverCreditView", info.Cast, SourceLink.For("discoverTitleDetails", api + "/details"))));
        }
        return request.Document(view.Title, ViewKind.Page, sections);
    }
}

/// <summary>
/// <c>discover/{kind}/{catalogueId}/request</c> (sheet, VIEWS.md 8.2): a <c>requestForm</c> over <c>requestOptions</c> that
/// submits <c>createRequest</c>: the quality the user may request, the seasons of a show, and the advanced fields
/// (request target, quality profile, root folder, tags) only with <c>CanRequestAdvanced</c>, marked admin-only and
/// store-hidden. Without any request right an empty state.
/// </summary>
public sealed class RequestSheetViewRoute(DiscoverService discover, IRequestService requests, ViewFeatures features, IServerTexts texts) : IViewRoute
{
    public const string FormSection = "request";

    public string Pattern => "discover/{kind}/{catalogueId}/request";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (DiscoverRouteValues.Parse(discover, request, "catalogueId") is not { } parsed || !await features.CatalogueAsync(cancellationToken).ConfigureAwait(false))
            return null;
        var (kind, catalogueId) = parsed;
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);
        var result = await discover.TitleAsync(request.Viewer, request.IsAdmin, kind, catalogueId, cancellationToken).ConfigureAwait(false);
        if (result.Status == StatusCodes.Status404NotFound)
            return null;
        if (result.Value is not { } view)
            return request.Document(null, ViewKind.Sheet, [BrowseBlocks.EmptySection("unavailable", ViewBlocks.EmptyState(Text(TextKeys.BrowseTitleUnavailable)))]);
        var title = texts.Format(language, TextKeys.BrowseRequestTitle, new Dictionary<string, object?> { ["title"] = view.Title });
        var rights = view.Rights;
        if (!RequestableTitles.CanRequest(rights, view.Requestable))
            return request.Document(title, ViewKind.Sheet, [BrowseBlocks.EmptySection("forbidden", ViewBlocks.EmptyState(Text(TextKeys.BrowseRequestForbidden)))]);

        var is4K = !rights.CanRequest;
        var fields = new List<Block>();
        if (rights.CanRequest && rights.CanRequest4K)
            fields.Add(FormBlocks.Field("toggle", new FieldProps { Name = "is4K", Label = Text(TextKeys.LabelsQualityUhd) }));
        var values = new JsonObject { ["kind"] = request.Values["kind"], ["catalogueId"] = catalogueId.ToString(), ["is4K"] = is4K };
        if (kind == DiscoverKind.Show)
        {
            var seasons = view.Seasons.Where(s => s.Number > 0).ToList();
            fields.Add(FormBlocks.Field("multiSelect", new FieldProps
            {
                Name = "seasons",
                Label = Text(TextKeys.BrowseRequestSeasons),
                Options = [.. seasons.Select(s => new FieldOption
                {
                    Value = s.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Label = s.Name ?? texts.Format(language, TextKeys.BrowseRequestSeason, new Dictionary<string, object?> { ["n"] = s.Number }),
                })],
            }));
            values["seasons"] = new JsonArray([.. seasons.Where(s => (is4K ? s.Uhd : s.Standard) == QualityState.None).Select(s => (JsonNode)s.Number)]);
        }
        if (rights.CanRequestAdvanced
            && (await requests.OptionsAsync(new RequestActor(request.UserId, request.IsAdmin), kind, is4K, cancellationToken).ConfigureAwait(false)).Value is { Targets.Count: > 0 } options)
        {
            fields.AddRange(AdvancedFields(language, options));
        }

        var submit = new SubmitAction { Operation = "createRequest", Method = "POST", Url = SourceLink.Api("requests"), Then = new BackThen() };
        var form = new Block
        {
            Type = "requestForm",
            V = 1,
            Props = ValueMap.Of((FormBlocks.ValuesProp, values)),
            Children = fields,
            Action = submit,
            A11y = new BlockA11y { Label = Text(TextKeys.BrowseRequestSubmit) },
        };
        return request.Document(title, ViewKind.Sheet, [ViewBlocks.Section(FormSection, form, staleOn: [ClientEventTypes.RequestChanged])]);
    }

    private IEnumerable<Block> AdvancedFields(string language, RequestOptions options)
    {
        string Text(string key) => texts.Format(language, key);
        var preset = options.Targets.FirstOrDefault(t => t.IsDefault) ?? options.Targets[0];
        Block[] fields =
        [
            FormBlocks.Field("select", new FieldProps
            {
                Name = "targetId",
                Label = Text(TextKeys.BrowseRequestTarget),
                Options = [.. options.Targets.Select(t => new FieldOption
                {
                    Value = t.TargetId.ToString(),
                    Label = t.IsDefault ? texts.Format(language, TextKeys.BrowseRequestDefaultTarget, new Dictionary<string, object?> { ["name"] = t.Name }) : t.Name,
                })],
            }),
            FormBlocks.Field("select", new FieldProps
            {
                Name = "qualityProfileId",
                Label = Text(TextKeys.BrowseRequestProfile),
                Options = [.. preset.QualityProfiles.Select(p => new FieldOption { Value = p.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), Label = p.Name })],
            }),
            FormBlocks.Field("select", new FieldProps
            {
                Name = "rootFolderPath",
                Label = Text(TextKeys.BrowseRequestRootFolder),
                Options = [.. preset.RootFolders.Select(f => new FieldOption { Value = f, Label = f })],
            }),
            FormBlocks.Field("multiSelect", new FieldProps
            {
                Name = "tags",
                Label = Text(TextKeys.BrowseRequestTags),
                Options = [.. preset.AvailableTags.Select(t => new FieldOption { Value = t.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), Label = t.Name })],
            }),
        ];
        return fields.Select(f => f.AdminOnly().StoreHidden());
    }
}
