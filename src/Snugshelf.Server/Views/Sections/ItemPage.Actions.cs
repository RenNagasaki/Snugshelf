using System.Globalization;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Views.Sections;

internal sealed partial class ItemPage
{
    /// <summary>
    /// <c>actionBar</c> (8.4, <c>focus: "initial"</c>): play or resume, the watched toggle, the trailer, then the options and
    /// keep or stop keeping when a deletion rule or an own keep mark concerns the item.
    /// </summary>
    public async Task<ViewSection> ActionsAsync(ItemActionOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var target = options.Play ? (await _target.Value.WaitAsync(cancellationToken).ConfigureAwait(false)).Target : null;
        var reviews = options.Review ? await _reviews.Value.WaitAsync(cancellationToken).ConfigureAwait(false) : null;
        var trailer = options.Trailer ? await TrailerAsync(cancellationToken).ConfigureAwait(false) : null;
        var buttons = new List<Block>();
        if (target is not null && EngineOf(target) is { } engine)
        {
            if (target.Resume)
            {
                buttons.Add(ViewBlocks.Button(Text(TextKeys.ViewItemsResume), Play(engine, target.ItemId, resume: true), icon: "resume", style: "primary"));
                buttons.Add(ViewBlocks.Button(Text(TextKeys.ViewItemsFromStart), Play(engine, target.ItemId, resume: false)));
            }
            else
            {
                buttons.Add(ViewBlocks.Button(Text(TextKeys.ViewPlay), Play(engine, target.ItemId, resume: false), icon: "play", style: "primary"));
            }
        }

        buttons.Add(Toggle(Text(TextKeys.ViewItemsWatched), "check", "watched"));
        if (trailer is not null)
        {
            var embed = new EngineAction
            {
                Engine = ViewEngines.TrailerEmbed,
                Params = ValueMap.Of(("videoKey", trailer), ("site", "youtube")),
            }.WebUrl(ExternalLinks.YouTubeWatch(trailer));
            buttons.Add(ViewBlocks.Button(Text(TextKeys.ViewItemsTrailer), embed, icon: "play"));
        }

        if (options.Favorite)
            buttons.Add(Toggle(Text(TextKeys.ViewItemsFavorite), "heart", "favorite"));
        if (options.Watchlist)
            buttons.Add(Toggle(Text(TextKeys.ViewItemsWatchlist), null, "watchlist"));
        if (options.Recommend && _item.CatalogueId is not null && _services.Kinds.RoleOf(_item.Kind)?.IsTopLevel() == true)
            buttons.Add(ViewBlocks.Button(Text(TextKeys.ViewItemsRecommend), new PresentAction { Route = $"item/{_item.Id}/recommend" }, icon: "share"));
        if (reviews is not null && _services.Social.ReviewButton(_request, _item.Id, reviews) is { } review)
            buttons.Add(review);
        var staleOn = new List<string> { $"{ClientEventTypes.ItemState}:{_item.Id}" };
        if (Keep() is { } keep)
        {
            buttons.Add(keep);
            staleOn.Add(ClientEventTypes.CleanupCandidate);
        }

        return ViewBlocks.Section(ActionsSection, new Block { Type = "actionBar", V = 1, Children = buttons }, staleOn: staleOn, focus: SectionFocus.Initial)
            .HostBuilt();
    }

    /// <summary>The video id of the first trailer, only while the server embeds trailers (<c>trailerEmbedEnabled</c>).</summary>
    private async Task<string?> TrailerAsync(CancellationToken cancellationToken) =>
        (await _extras.Value.WaitAsync(cancellationToken).ConfigureAwait(false)).Trailers is { Count: > 0 } trailers
        && (await _services.Settings.PresentationAsync(cancellationToken).ConfigureAwait(false)).TrailerEmbedEnabled
            ? trailers[0].Key
            : null;

    /// <summary>The engine of the target's kind: the item's own, or for a container the one of the entries of its library type.</summary>
    private string? EngineOf(PlayTargetView target)
    {
        var kinds = _services.Kinds;
        if (target.ItemId == _item.Id)
            return kinds.Describe(_item.Kind)?.Engine;
        return kinds.LibraryTypesWith(ItemKindRole.SeriesEntry).Select(kinds.ForLibraryType)
            .FirstOrDefault(type => type.Any(k => k.Kind == _item.Kind))?.FirstOrDefault(k => k.Role == ItemKindRole.SeriesEntry)?.Engine;
    }

    private static EngineAction Play(string engine, Guid itemId, bool resume) =>
        new() { Engine = engine, Params = ValueMap.Of(("itemId", itemId.ToString()), ("resume", resume)) };

    private Block Toggle(string label, string? icon, string field)
    {
        var url = SourceLink.Api($"items/{_item.Id}/state");
        CallAction Set(bool value) => new() { Operation = "setItemState", Method = "PUT", Url = url, Body = ValueMap.Of((field, value)) };
        return ViewBlocks.Button(label, new ToggleAction { Bind = $"userState.{field}", On = Set(true), Off = Set(false) }, icon: icon);
    }

    /// <summary>
    /// Keep (when a deletion rule will delete the item) or stop keeping (an own keep mark) through <c>keepItem</c> and
    /// <c>unkeepItem</c>; <c>null</c> when neither applies.
    /// </summary>
    private Block? Keep()
    {
        var url = SourceLink.Api($"items/{_item.Id}/keep");
        var refresh = new RefreshThen { Sections = [ActionsSection, HeaderSection] };
        if (_item.Cleanup is { KeptByMe: true } kept)
        {
            var label = kept.KeptByMeUntil is { } until
                ? Text(TextKeys.ViewItemsKeptUntil, new Dictionary<string, object?> { ["date"] = Day(until) })
                : Text(TextKeys.ViewItemsUnkeep);
            return ViewBlocks.Button(label, new CallAction { Operation = "unkeepItem", Method = "DELETE", Url = url, Then = refresh });
        }

        return _item.Cleanup is { DeleteAt: not null }
            ? ViewBlocks.Button(Text(TextKeys.ViewItemsKeep), new CallAction { Operation = "keepItem", Method = "POST", Url = url, Body = ValueMap.Empty, Then = refresh })
            : null;
    }

    private string Day(DateTimeOffset at) =>
        _services.Labels.AirDate(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, _services.Loaded.TimeZone ?? TimeZoneInfo.Utc).DateTime), _request.Language);

    private string VersionLabel(MediaVersionView version, int number) =>
        version.Name
        ?? (version.Height is { } height ? height.ToString(CultureInfo.InvariantCulture) + "p" : null)
        ?? Text(TextKeys.ViewItemsVersionNumbered, new Dictionary<string, object?> { ["n"] = number });
}
