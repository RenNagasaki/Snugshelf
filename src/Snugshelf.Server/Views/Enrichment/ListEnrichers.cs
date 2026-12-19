using System.Text.Json.Nodes;
using Snugshelf.Core.Notifications;
using Snugshelf.Data.Notifications;
using Snugshelf.Data.Social;
using Snugshelf.Integrations.YouTube;
using Snugshelf.Server.Localization;
using static Snugshelf.Server.Views.Enrichment.JsonRead;

namespace Snugshelf.Server.Views.Enrichment;

/// <summary><c>PersonView</c>: route and photo; the titles in libraries.</summary>
public sealed class PersonViewEnricher : IModelEnricher
{
    public string Model => EnrichedModels.PersonView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        EnrichmentScope.Write(entry, new LabelSet(), new ModelView(ModelRoutes.Person(String(entry, "id")), null, String(entry, "photoUrl"), null));
        scope.Nested(entry["items"], EnrichedModels.ItemCard);
    }
}

/// <summary><c>PersonHit</c>: the title count; route and photo.</summary>
public sealed class PersonHitEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.PersonHit;

    public void Enrich(JsonObject entry, EnrichmentScope scope) =>
        EnrichmentScope.Write(entry,
            new LabelSet().Add("subtitle", Long(entry, "itemCount") is { } count ? labels.Count(CountUnit.Titles, count, scope.Language) : null),
            new ModelView(ModelRoutes.Person(String(entry, "id")), null, String(entry, "photoUrl"), null));
}

/// <summary>
/// <c>NotificationView</c>: the line the WebUI bell shows (<c>text</c>) and the relative time; the route of the target (an
/// item, else a Discover title); actions <c>markRead</c> (unread only) and <c>delete</c>.
/// </summary>
public sealed class NotificationEnricher(ILabelFormatter labels, IServerTexts texts) : IModelEnricher
{
    public string Model => EnrichedModels.NotificationView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var target = Object(entry, "target");
        var route = target is null ? null
            : ModelRoutes.Item(String(target, "itemId")) ?? ModelRoutes.Discover(String(target, "kind")?.ToLowerInvariant(), String(target, "catalogueId"));
        var id = String(entry, "id");
        EnrichmentScope.Write(entry,
            new LabelSet()
                .Add("text", Line(entry, scope.Language))
                .Add("relative", Time(entry, "createdAt") is { } at ? labels.Relative(at, scope.Language) : null),
            new ModelView(route, null, null, null, new ActionSet()
                .Add(id is not null && !Bool(entry, "read"), ModelActions.MarkRead, $"notifications/{id}/read")
                .Add(id is not null, ModelActions.Delete, $"notifications/{id}")
                .ToMap()));
    }

    private string Line(JsonObject entry, string language)
    {
        var title = String(entry, "title") ?? texts.Format(language, TextKeys.LabelsUnknownTitle);
        var details = Object(entry, "details");
        string Detail(string key) => details is not null && String(details, key) is { } value ? value : string.Empty;
        Dictionary<string, object?> Episode() => new()
        {
            ["show"] = title,
            ["season"] = Detail(NotificationDetailKeys.Season),
            ["episode"] = Detail(NotificationDetailKeys.Episode),
        };
        return String(entry, "kind") switch
        {
            NotificationKinds.YouTubeVideo when String(entry, "title") is null => texts.Format(language, TextKeys.LabelsTextYouTubeVideoGeneric),
            NotificationKinds.RequestAvailable => texts.Format(language,
                Detail(NotificationDetailKeys.Quality) == "4k" ? TextKeys.LabelsTextRequestAvailableUhd : TextKeys.LabelsTextRequestAvailable,
                new Dictionary<string, object?> { ["title"] = title }),
            NotificationKinds.EpisodeOnShelf => texts.Format(language, TextKeys.LabelsTextEpisodeOnShelf, Episode()),
            NotificationKinds.EpisodeAired => texts.Format(language, TextKeys.LabelsTextEpisodeAired, Episode()),
            NotificationKinds.YouTubeVideo when Detail(YouTubeVideoDetails.ChannelTitle) is { Length: > 0 } channel =>
                texts.Format(language, TextKeys.LabelsTextYouTubeVideo, new Dictionary<string, object?> { ["channel"] = channel, ["title"] = title }),
            NotificationKinds.Recommendation => RecommendationEnricher.Line(texts, language,
                Detail(RecommendationDetailKeys.FromName) is { Length: > 0 } from ? from : null, title),
            _ => texts.Format(language, TextKeys.LabelsTextOther, new Dictionary<string, object?> { ["title"] = title }),
        };
    }
}

/// <summary>
/// <c>RecommendationView</c>: the title of the library item, else of the Discover title (<c>title</c>), the line
/// "<c>from</c> recommends <c>title</c>" (<c>text</c>) and the relative time; route and poster of the item, else of the
/// Discover title; both nested. Actions <c>dismiss</c>, and from another user <c>report</c> and <c>blockSender</c>.
/// </summary>
public sealed class RecommendationEnricher(ILabelFormatter labels, IServerTexts texts) : IModelEnricher
{
    public string Model => EnrichedModels.RecommendationView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var item = Object(entry, "item");
        var title = Object(entry, "title");
        var route = (item is null ? null : ModelRoutes.Item(String(item, "id")))
            ?? ModelRoutes.Discover(String(entry, "kind")?.ToLowerInvariant(), String(entry, "catalogueId"));
        var poster = ItemValues.PosterUrl(item) ?? (title is null ? null : String(title, "posterUrl"));
        var name = (item is null ? null : String(item, "title")) ?? (title is null ? null : String(title, "title"));
        var from = Object(entry, "from");
        var sender = from is null ? null : String(from, "id");
        var id = String(entry, "id");
        var foreign = id is not null && scope.IsOtherUser(sender);
        EnrichmentScope.Write(entry,
            new LabelSet()
                .Add("title", name ?? texts.Format(scope.Language, TextKeys.LabelsUnknownTitle))
                .Add("text", Line(texts, scope.Language, from is null ? null : String(from, "name"), name ?? texts.Format(scope.Language, TextKeys.LabelsUnknownTitle)))
                .Add("relative", Time(entry, "createdAt") is { } at ? labels.Relative(at, scope.Language) : null),
            new ModelView(route, null, poster, null, new ActionSet()
                .Add(id is not null, ModelActions.Dismiss, $"recommendations/{id}/dismiss")
                .Add(foreign, ModelActions.Report, $"recommendations/{id}/report")
                .Add(foreign, ModelActions.BlockSender, $"users/me/blocks/{sender}")
                .ToMap()));
        scope.Nested(item, EnrichedModels.ItemCard);
        scope.Nested(title, EnrichedModels.DiscoverEntry);
    }

    /// <summary>"<paramref name="from"/> recommends <paramref name="title"/> to you", "Someone" without a sender name.</summary>
    internal static string Line(IServerTexts texts, string language, string? from, string title) =>
        texts.Format(language, TextKeys.LabelsTextRecommendation, new Dictionary<string, object?>
        {
            ["from"] = string.IsNullOrWhiteSpace(from) ? texts.Format(language, TextKeys.LabelsUnknownSender) : from,
            ["title"] = title,
        });
}

/// <summary><c>ItemReviewView</c>: relative time of the last change; on another user's review <c>report</c> and <c>blockAuthor</c>.</summary>
public sealed class ReviewEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.ItemReviewView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var id = String(entry, "id");
        var author = Object(entry, "author") is { } brief ? String(brief, "id") : null;
        var foreign = id is not null && scope.IsOtherUser(author);
        EnrichmentScope.Write(entry,
            new LabelSet().Add("relative", (Time(entry, "updatedAt") ?? Time(entry, "createdAt")) is { } at ? labels.Relative(at, scope.Language) : null),
            new ModelView(null, null, null, null, new ActionSet()
                .Add(foreign, ModelActions.Report, $"reviews/{id}/report")
                .Add(foreign, ModelActions.BlockAuthor, $"users/me/blocks/{author}")
                .ToMap()));
    }
}

/// <summary><c>PlaylistSummary</c>: the title count; route.</summary>
public sealed class PlaylistSummaryEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.PlaylistSummary;

    public void Enrich(JsonObject entry, EnrichmentScope scope) =>
        EnrichmentScope.Write(entry,
            new LabelSet().Add("subtitle", Long(entry, "entryCount") is { } count ? labels.Count(CountUnit.Titles, count, scope.Language) : null),
            new ModelView(ModelRoutes.Playlist(String(entry, "id")), null, null, null));
}

/// <summary><c>PlaylistView</c>: the title count; route; the entries, which learn the playlist and its whole order.</summary>
public sealed class PlaylistViewEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.PlaylistView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var count = entry["entries"] is JsonArray entries ? labels.Count(CountUnit.Titles, entries.Count, scope.Language) : null;
        var id = String(entry, "id");
        EnrichmentScope.Write(entry, new LabelSet().Add("subtitle", count), new ModelView(ModelRoutes.Playlist(id), null, null, null));
        var order = Objects(entry, "entries").Select(e => String(e, "entryId")).ToList();
        scope.Nested(entry["entries"], EnrichedModels.PlaylistEntryView, scope.Request with
        {
            PlaylistId = Guid.TryParse(id, out var playlist) ? playlist : null,
            PlaylistOrder = order.All(e => e is not null) ? order.OfType<string>().ToList() : null,
        });
    }
}

/// <summary>
/// <c>PlaylistEntryView</c>: route and poster of the item; the item. With a known playlist (playlists are always the
/// caller's own) <c>remove</c>; with its whole order also <c>moveUp</c>/<c>moveDown</c> (body <c>entryIds</c>: the order
/// with this entry swapped with its neighbour), left out at the ends.
/// </summary>
public sealed class PlaylistEntryEnricher : IModelEnricher
{
    public string Model => EnrichedModels.PlaylistEntryView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var item = Object(entry, "item");
        var entryId = String(entry, "entryId");
        var playlist = scope.Request.PlaylistId;
        var order = scope.Request.PlaylistOrder;
        var index = order is null || entryId is null ? -1 : order.ToList().IndexOf(entryId);
        var actions = new ActionSet()
            .Add(playlist is not null && entryId is not null, ModelActions.Remove, $"playlists/{playlist}/items/{entryId}")
            .Add(playlist is not null && index > 0, ModelActions.MoveUp, $"playlists/{playlist}/order", Moved(order, index, index - 1))
            .Add(playlist is not null && index >= 0 && index < (order?.Count ?? 0) - 1, ModelActions.MoveDown, $"playlists/{playlist}/order", Moved(order, index, index + 1));
        EnrichmentScope.Write(entry, new LabelSet(),
            new ModelView(item is null ? null : ModelRoutes.Item(String(item, "id")), item is null ? null : ItemValues.Progress(item), ItemValues.PosterUrl(item), null,
                actions.ToMap()));
        scope.Nested(item, EnrichedModels.ItemCard, scope.Request with { PlaylistId = null, PlaylistOrder = null, EditableCollectionId = null });
    }

    private static JsonObject? Moved(IReadOnlyList<string>? order, int from, int to)
    {
        if (order is null || from < 0 || to < 0 || to >= order.Count)
            return null;
        var moved = order.ToList();
        (moved[from], moved[to]) = (moved[to], moved[from]);
        return new JsonObject { ["entryIds"] = new JsonArray([.. moved.Select(id => (JsonNode)JsonValue.Create(id))]) };
    }
}

/// <summary><c>CollectionView</c>: the title count; route and the first preview poster; the preview cards.</summary>
public sealed class CollectionEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.CollectionView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        EnrichmentScope.Write(entry,
            new LabelSet().Add("subtitle", Long(entry, "itemCount") is { } count ? labels.Count(CountUnit.Titles, count, scope.Language) : null),
            new ModelView(ModelRoutes.Collection(String(entry, "id")), null, ItemValues.PosterUrl(Objects(entry, "preview").FirstOrDefault()), null));
        scope.Nested(entry["preview"], EnrichedModels.ItemCard, scope.Request with { EditableCollectionId = null });
    }
}

/// <summary><c>HistoryEntry</c>: relative play time; route and poster of the item; the item.</summary>
public sealed class HistoryEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.HistoryEntry;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var item = Object(entry, "item");
        EnrichmentScope.Write(entry,
            new LabelSet().Add("relative", Time(entry, "playedAt") is { } at ? labels.Relative(at, scope.Language) : null),
            new ModelView(item is null ? null : ModelRoutes.Item(String(item, "id")), null, ItemValues.PosterUrl(item), null));
        scope.Nested(item, EnrichedModels.ItemCard);
    }
}

/// <summary>
/// <c>KeepMarkView</c>: when the keep mark ends (relative, a date from a week on); route of the item; <c>unkeep</c>
/// (the own mark, or the admin lock with <c>locked=true</c> only in an admin-capable client).
/// </summary>
public sealed class KeepEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.KeepMarkView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var itemId = String(entry, "itemId");
        var locked = Bool(entry, "locked");
        EnrichmentScope.Write(entry,
            new LabelSet().Add("expiresAt", Time(entry, "expiresAt") is { } at ? labels.Relative(at, scope.Language) : null),
            new ModelView(ModelRoutes.Item(itemId), null, null, null, new ActionSet()
                .Add(itemId is not null && scope.Caller is not null && (!locked || scope.Context.AdminCapable), ModelActions.Unkeep,
                    locked ? $"items/{itemId}/keep?locked=true" : $"items/{itemId}/keep")
                .ToMap()));
    }
}
