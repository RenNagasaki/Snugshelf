using System.Globalization;
using System.Text.Json.Nodes;
using Snugshelf.Server.Localization;
using static Snugshelf.Server.Views.Enrichment.JsonRead;

namespace Snugshelf.Server.Views.Enrichment;

/// <summary>
/// <c>ChannelSummary</c>: number and name (<c>title</c>), age rating; the logo; now and next program. A channel the caller
/// may edit (<c>canEdit</c>: owner or admin, the rule of <c>updateChannel</c> and <c>deleteChannel</c>) has the channel
/// editor as its route and <c>delete</c> (<c>deleteChannel</c>).
/// </summary>
public sealed class ChannelSummaryEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.ChannelSummary;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var id = String(entry, "id");
        var editable = id is not null && Bool(entry, "canEdit");
        var number = Long(entry, "number");
        EnrichmentScope.Write(entry,
            new LabelSet()
                .Add("title", number is null ? String(entry, "name") : string.Create(CultureInfo.InvariantCulture, $"{number} {String(entry, "name")}").Trim())
                .Add("ageRating", labels.AgeRating(null, (int?)Long(entry, "ageRating"), scope.Language)),
            new ModelView(editable ? ModelRoutes.ChannelEditor(id) : null, null, String(entry, "logoUrl"), null, new ActionSet()
                .Add(editable && scope.Caller is not null, ModelActions.Delete, $"channels/{id}")
                .ToMap()));
        scope.Nested(entry["now"], EnrichedModels.ProgramView);
        scope.Nested(entry["next"], EnrichedModels.ProgramView);
    }
}

/// <summary><c>ChannelView</c>: age rating; the logo.</summary>
public sealed class ChannelViewEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.ChannelView;

    public void Enrich(JsonObject entry, EnrichmentScope scope) =>
        EnrichmentScope.Write(entry,
            new LabelSet().Add("ageRating", labels.AgeRating(null, (int?)Long(entry, "ageRating"), scope.Language)),
            new ModelView(null, null, String(entry, "logoUrl"), null));
}

/// <summary>
/// <c>NowView</c>: the time left of the running program and its progress, both at the answer's <c>serverTime</c> (not the
/// clock of the enrichment, so equal answers stay equal); the programs.
/// </summary>
public sealed class NowEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.NowView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var program = Object(entry, "program");
        var now = Time(entry, "serverTime");
        var (start, end) = program is null ? (null, null) : (Time(program, "startsAt"), Time(program, "endsAt"));
        double? progress = null;
        string? remaining = null;
        if (now is { } at && start is { } from && end is { } to && to > from)
        {
            progress = Math.Clamp((at - from) / (to - from), 0, 1);
            remaining = at < to ? labels.Remaining(to - at, scope.Language) : null;
        }
        EnrichmentScope.Write(entry, new LabelSet().Add("remaining", remaining), new ModelView(null, progress, null, null));
        scope.Nested(program, EnrichedModels.ProgramView);
        scope.Nested(entry["next"], EnrichedModels.ProgramView);
    }
}

/// <summary><c>GuideChannel</c>: the logo; the programs.</summary>
public sealed class GuideChannelEnricher : IModelEnricher
{
    public string Model => EnrichedModels.GuideChannel;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        EnrichmentScope.Write(entry, new LabelSet(), new ModelView(null, null, String(entry, "logoUrl"), null));
        scope.Nested(entry["programs"], EnrichedModels.ProgramView);
    }
}

/// <summary><c>ProgramView</c>: duration and the time range in the server's time zone ("20:15 – 21:45").</summary>
public sealed class ProgramEnricher(ILabelFormatter labels, TimeZoneInfo zone) : IModelEnricher
{
    private const string RangeSeparator = " – ";

    public string Model => EnrichedModels.ProgramView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var lang = scope.Language;
        var start = Time(entry, "startsAt");
        var end = Time(entry, "endsAt");
        var duration = start is { } from && end is { } to && to > from ? labels.Duration(to - from, lang) : null;
        var time = start is { } a && end is { } b ? ClockTime(a, lang) + RangeSeparator + ClockTime(b, lang) : null;
        EnrichmentScope.Write(entry, new LabelSet().Add("duration", duration).Add("time", time), new ModelView(null, null, null, null));
    }

    private string ClockTime(DateTimeOffset at, string language) =>
        TimeZoneInfo.ConvertTime(at, zone).ToString("t", LanguageCultures.Of(LanguageCultures.Normalize(language)));
}
