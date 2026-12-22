using System.Text.Json.Nodes;
using Snugshelf.Server.Localization;
using static Snugshelf.Server.Views.Enrichment.JsonRead;

namespace Snugshelf.Server.Views.Enrichment;

/// <summary>
/// <c>FeedEntryView</c> (<c>listFeedEntries</c>, the feed entry page): source title and relative publish time
/// (<c>subtitle</c>), <c>relative</c>; the thumbnail as poster, the route <c>feed-entry/{id}</c> and, for a signed-in
/// caller, <c>watched</c> and <c>unwatched</c> (<c>setFeedEntryState</c>), both always, so a toggle has both sides.
/// </summary>
public sealed class FeedEntryEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.FeedEntryView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var relative = Time(entry, "publishedAt") is { } at ? labels.Relative(at, scope.Language) : null;
        var id = String(entry, "id");
        var known = id is not null && scope.Caller is not null;
        var path = $"feeds/entries/{id}/state";
        EnrichmentScope.Write(entry,
            new LabelSet()
                .Add("subtitle", LabelSet.Join(String(entry, "sourceTitle"), relative))
                .Add("relative", relative),
            new ModelView(ModelRoutes.FeedEntry(id), null, String(entry, "thumbnailUrl"), null, new ActionSet()
                .Add(known, ModelActions.Watched, path, new JsonObject { ["watched"] = true })
                .Add(known, ModelActions.Unwatched, path, new JsonObject { ["watched"] = false })
                .ToMap()));
    }
}

/// <summary><c>FeedFollowView</c> (<c>listFeedFollows</c>, <c>followFeed</c>): the source's thumbnail as poster.</summary>
public sealed class FeedFollowEnricher : IModelEnricher
{
    public string Model => EnrichedModels.FeedFollowView;

    public void Enrich(JsonObject entry, EnrichmentScope scope) =>
        EnrichmentScope.Write(entry, new LabelSet(), new ModelView(null, null, String(entry, "thumbnailUrl"), null));
}
