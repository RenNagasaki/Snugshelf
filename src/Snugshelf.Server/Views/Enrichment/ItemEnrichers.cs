using System.Globalization;
using System.Text.Json.Nodes;
using Snugshelf.Server.Localization;
using static Snugshelf.Server.Views.Enrichment.JsonRead;

namespace Snugshelf.Server.Views.Enrichment;

/// <summary>Values shared by the item models (<c>ItemCard</c>, <c>ItemView</c>).</summary>
internal static class ItemValues
{
    private const double TicksPerSecond = TimeSpan.TicksPerSecond;

    public static string? Year(JsonObject entry) =>
        Long(entry, "year") is { } year ? year.ToString(CultureInfo.InvariantCulture) : null;

    public static double? RuntimeSeconds(JsonObject entry) => Number(entry, "runtimeSeconds") is > 0 and var seconds ? seconds : null;

    public static double? PositionSeconds(JsonObject entry) =>
        Object(entry, "userState") is { } state && Number(state, "positionTicks") is > 0 and var ticks ? ticks / TicksPerSecond : null;

    public static double? Progress(JsonObject entry) => ModelView.ProgressOf(PositionSeconds(entry), RuntimeSeconds(entry));

    public static string? Remaining(JsonObject entry, ILabelFormatter labels, string language) =>
        PositionSeconds(entry) is { } position && RuntimeSeconds(entry) is { } runtime && position < runtime
            ? labels.Remaining(TimeSpan.FromSeconds(runtime - position), language)
            : null;

    public static string? Runtime(JsonObject entry, ILabelFormatter labels, string language) =>
        RuntimeSeconds(entry) is { } seconds ? labels.Runtime(TimeSpan.FromSeconds(seconds), language) : null;

    public static string? Duration(JsonObject entry, ILabelFormatter labels, string language) =>
        RuntimeSeconds(entry) is { } seconds ? labels.Duration(TimeSpan.FromSeconds(seconds), language) : null;

    /// <summary>"S2 E4" for an episode with both numbers.</summary>
    public static string? EpisodeCode(JsonObject entry, ILabelFormatter labels, string language) =>
        Is(entry, "kind", "episode") && Long(entry, "parentIndexNumber") is { } season && Long(entry, "indexNumber") is { } episode
            ? labels.EpisodeCode((int)season, (int)episode, language)
            : null;

    public static string? DeleteAt(DateTimeOffset? at, ILabelFormatter labels, string language) =>
        at is { } value ? labels.DeleteAt(value, language) : null;

    public static string? PosterUrl(JsonObject? card) => card is not null && Object(card, "poster") is { } poster ? String(poster, "url") : null;
}

/// <summary>
/// <c>ItemCard</c>: subtitle by kind, runtime, remaining time, delete date; route, progress, poster; answered for a manual
/// collection the caller may edit, <c>removeFromCollection</c> (body <c>{ "remove": [id] }</c>).
/// </summary>
public sealed class ItemCardEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.ItemCard;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var lang = scope.Language;
        var runtime = ItemValues.Runtime(entry, labels, lang);
        var duration = ItemValues.Duration(entry, labels, lang);
        var remaining = ItemValues.Remaining(entry, labels, lang);
        var year = ItemValues.Year(entry);
        var id = String(entry, "id");
        var collection = scope.Request.EditableCollectionId;
        var subtitle = String(entry, "kind")?.ToLowerInvariant() switch
        {
            "episode" => LabelSet.Join(ItemValues.EpisodeCode(entry, labels, lang), remaining),
            "movie" => LabelSet.Join(year, remaining ?? runtime),
            "show" => year,
            "clip" => remaining ?? duration,
            _ => null,
        };
        EnrichmentScope.Write(entry,
            new LabelSet()
                .Add("subtitle", subtitle)
                .Add("runtime", runtime)
                .Add("duration", duration)
                .Add("remaining", remaining)
                .Add("deleteAt", ItemValues.DeleteAt(Time(entry, "deleteAt"), labels, lang)),
            new ModelView(ModelRoutes.Item(id), ItemValues.Progress(entry), ItemValues.PosterUrl(entry), null, new ActionSet()
                .Add(id is not null && collection is not null, ModelActions.RemoveFromCollection, $"collections/{collection}/items",
                    new JsonObject { ["remove"] = new JsonArray(JsonValue.Create(id)) })
                .ToMap()));
    }
}

/// <summary><c>ItemView</c>: meta line, runtime, age rating, release date, delete date; route, progress, poster, backdrop; credits.</summary>
public sealed class ItemViewEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.ItemView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var lang = scope.Language;
        var runtime = ItemValues.Runtime(entry, labels, lang);
        var ageRating = labels.AgeRating(String(entry, "contentRating"), (int?)(Long(entry, "effectiveAgeRating") ?? Long(entry, "ageRating")), lang);
        var release = Date(entry, "releaseDate");
        var deleteAt = Object(entry, "cleanup") is { } cleanup ? Time(cleanup, "deleteAt") : null;
        EnrichmentScope.Write(entry,
            new LabelSet()
                .Add("subtitle", ItemValues.EpisodeCode(entry, labels, lang))
                .Add("meta", LabelSet.Join(ItemValues.Year(entry), runtime, ageRating))
                .Add("runtime", runtime)
                .Add("remaining", ItemValues.Remaining(entry, labels, lang))
                .Add("ageRating", ageRating)
                .Add("airDate", release is { } day ? labels.AirDate(day, lang) : null)
                .Add("deleteAt", ItemValues.DeleteAt(deleteAt, labels, lang)),
            new ModelView(ModelRoutes.Item(String(entry, "id")), ItemValues.Progress(entry), Image(entry, "poster"), Image(entry, "backdrop")));
        scope.Nested(entry["credits"], EnrichedModels.ItemCreditView);
    }

    private static string? Image(JsonObject entry, string kind) =>
        Objects(entry, "images").FirstOrDefault(i => Is(i, "kind", kind)) is { } image ? String(image, "url") : null;
}

/// <summary><c>ItemCreditView</c> and <c>DiscoverCreditView</c>: the person's route and photo.</summary>
public sealed class CreditEnricher(string model) : IModelEnricher
{
    public string Model { get; } = model;

    public void Enrich(JsonObject entry, EnrichmentScope scope) =>
        EnrichmentScope.Write(entry, new LabelSet(), new ModelView(ModelRoutes.Person(String(entry, "personId")), null, String(entry, "photoUrl"), null));
}
