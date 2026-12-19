using System.Globalization;
using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.Server.Localization;
using static Snugshelf.Server.Views.Enrichment.JsonRead;

namespace Snugshelf.Server.Views.Enrichment;

/// <summary>Values shared by the Discover models.</summary>
internal static class DiscoverValues
{
    public static string? Year(JsonObject entry) =>
        Long(entry, "year") is { } year ? year.ToString(CultureInfo.InvariantCulture) : null;

    public static string? Route(JsonObject entry) => ModelRoutes.Discover(String(entry, "kind")?.ToLowerInvariant(), String(entry, "catalogueId"));

    public static QualityState State(string? text) =>
        Enum.TryParse<QualityState>(text, ignoreCase: true, out var state) && Enum.IsDefined(state) ? state : QualityState.None;

    /// <summary>The standard quality's state when it has one, else the 4K state (the store policy maps both).</summary>
    public static string? Availability(QualityState standard, QualityState uhd, ILabelFormatter labels, bool apple, string language) =>
        standard != QualityState.None ? labels.Availability(standard, uhd: false, apple, language)
        : uhd != QualityState.None ? labels.Availability(uhd, uhd: true, apple, language)
        : null;

    /// <summary>The availability text of an <c>Availability</c> object (<c>{ standard: { state }, uhd: { state } }</c>).</summary>
    public static string? Availability(JsonObject entry, ILabelFormatter labels, bool apple, string language)
    {
        if (Object(entry, "availability") is not { } availability)
            return null;
        return Availability(QualityOf(availability, "standard"), QualityOf(availability, "uhd"), labels, apple, language);

        static QualityState QualityOf(JsonObject availability, string quality) =>
            Object(availability, quality) is { } value ? State(String(value, "state")) : QualityState.None;
    }
}

/// <summary><c>DiscoverEntry</c>: year and availability; the Discover route and the poster.</summary>
public sealed class DiscoverEntryEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.DiscoverEntry;

    public void Enrich(JsonObject entry, EnrichmentScope scope) =>
        EnrichmentScope.Write(entry,
            new LabelSet()
                .Add("subtitle", DiscoverValues.Year(entry))
                .Add("availability", DiscoverValues.Availability(entry, labels, scope.Apple, scope.Language)),
            new ModelView(DiscoverValues.Route(entry), null, String(entry, "posterUrl"), null));
}

/// <summary><c>DiscoverTitleView</c>: year, season count, availability; route and poster; the seasons.</summary>
public sealed class DiscoverTitleEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.DiscoverTitleView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var seasons = Is(entry, "kind", "show") && entry["seasons"] is JsonArray list
            ? labels.Count(CountUnit.Seasons, list.Count, scope.Language)
            : null;
        EnrichmentScope.Write(entry,
            new LabelSet()
                .Add("subtitle", DiscoverValues.Year(entry))
                .Add("meta", LabelSet.Join(DiscoverValues.Year(entry), seasons))
                .Add("availability", DiscoverValues.Availability(entry, labels, scope.Apple, scope.Language)),
            new ModelView(DiscoverValues.Route(entry), null, String(entry, "posterUrl"), null));
        scope.Nested(entry["seasons"], EnrichedModels.DiscoverSeasonView);
    }
}

/// <summary><c>DiscoverSeasonView</c>: episode count, air date and availability of one season.</summary>
public sealed class DiscoverSeasonEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.DiscoverSeasonView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var lang = scope.Language;
        var episodes = Long(entry, "episodeCount") is { } count ? labels.Count(CountUnit.Episodes, count, lang) : null;
        EnrichmentScope.Write(entry,
            new LabelSet()
                .Add("subtitle", episodes)
                .Add("airDate", Date(entry, "airDate") is { } day ? labels.AirDate(day, lang) : null)
                .Add("availability", DiscoverValues.Availability(
                    DiscoverValues.State(String(entry, "standard")), DiscoverValues.State(String(entry, "uhd")), labels, scope.Apple, lang)),
            new ModelView(null, null, null, null));
    }
}

/// <summary><c>DiscoverDetailsView</c>: meta line, runtime, age rating, availability; route, poster, backdrop; cast and crew.</summary>
public sealed class DiscoverDetailsEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.DiscoverDetailsView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var lang = scope.Language;
        var runtime = Long(entry, "runtimeMinutes") is > 0 and var minutes ? labels.Runtime(TimeSpan.FromMinutes(minutes), lang) : null;
        var ageRating = labels.AgeRating(String(entry, "contentRating"), (int?)Long(entry, "ageRating"), lang);
        EnrichmentScope.Write(entry,
            new LabelSet()
                .Add("subtitle", DiscoverValues.Year(entry))
                .Add("meta", LabelSet.Join(DiscoverValues.Year(entry), runtime, ageRating))
                .Add("runtime", runtime)
                .Add("ageRating", ageRating)
                .Add("availability", DiscoverValues.Availability(entry, labels, scope.Apple, lang)),
            new ModelView(DiscoverValues.Route(entry), null, String(entry, "posterUrl"), String(entry, "backdropUrl")));
        scope.Nested(entry["cast"], EnrichedModels.DiscoverCreditView);
        scope.Nested(entry["crew"], EnrichedModels.DiscoverCreditView);
    }
}

/// <summary>
/// <c>RequestView</c>: the status text (D147 under <c>apple</c>) and the quality; route of the Discover title and the
/// poster; <c>cancel</c> on the caller's own request while pending or failed, on any request in an admin-capable client
/// (the rules of <c>cancelRequest</c>). The policy fields are cleared afterwards by <see cref="ModelPolicies"/>.
/// </summary>
public sealed class RequestEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.RequestView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        MediaRequestStatus? status = Enum.TryParse<MediaRequestStatus>(String(entry, "status"), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : null;
        var id = String(entry, "id");
        var own = scope.IsCaller(String(entry, "userId"));
        EnrichmentScope.Write(entry,
            new LabelSet()
                .Add("status", status is { } known ? labels.RequestStatus(known, scope.Apple, scope.Language) : null)
                .Add("quality", labels.Quality(Bool(entry, "is4K"), scope.Language)),
            new ModelView(DiscoverValues.Route(entry), null, String(entry, "posterUrl"), null, new ActionSet()
                .Add(id is not null && CanCancel(own, status, scope.Context.AdminCapable), ModelActions.Cancel, $"requests/{id}")
                .ToMap()));
    }

    /// <summary>The rule of <c>cancelRequest</c>: the caller's own request while pending or failed, any request in an admin-capable client.</summary>
    internal static bool CanCancel(bool own, MediaRequestStatus? status, bool adminCapable) =>
        (own && status is MediaRequestStatus.Pending or MediaRequestStatus.Failed) || adminCapable;
}
