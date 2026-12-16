using System.Text.Json.Nodes;
using Snugshelf.Core.Requests;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Views.Enrichment;

/// <summary>
/// Store policy <c>apple</c> (D147, VIEWS.md 6.4 item 5) and the admin field rule (VIEWS.md 1 principle 4) on serialized
/// models, after their labels are computed. Documents and raw operations go through the same rules.
/// </summary>
public static class ModelPolicies
{
    /// <summary>Request target fields an admin sees only in a client with the admin capability.</summary>
    public static readonly IReadOnlyList<string> RequestTargetFields = ["targetId", "targetName", "qualityProfileId", "rootFolderPath", "tags"];

    /// <summary>Request fields that tell how a title arrives, cleared under <c>apple</c> besides the target fields.</summary>
    public static readonly IReadOnlyList<string> RequestArrivalFields = ["progress", "failureCode"];

    public static void Apply(JsonObject entry, string model, ResolveContext context)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(context);
        if (model == EnrichedModels.RequestView)
        {
            if (context.IsApple)
                Clear(entry, RequestArrivalFields);
            if (context.IsApple || !context.AdminCapable)
            {
                Clear(entry, RequestTargetFields);
                entry["targetFallback"] = false;
            }
            return;
        }
        if (!context.IsApple)
            return;
        switch (model)
        {
            case EnrichedModels.DiscoverEntry or EnrichedModels.DiscoverTitleView or EnrichedModels.DiscoverDetailsView:
                if (JsonRead.Object(entry, "availability") is { } availability)
                    foreach (var quality in new[] { "standard", "uhd" })
                        if (JsonRead.Object(availability, quality) is { } state)
                        {
                            state["state"] = AppleState(JsonRead.String(state, "state"));
                            state["progress"] = null;
                        }
                break;
            case EnrichedModels.DiscoverSeasonView:
                foreach (var quality in new[] { "standard", "uhd" })
                    if (entry.ContainsKey(quality))
                        entry[quality] = AppleState(JsonRead.String(entry, quality));
                break;
        }
    }

    /// <summary>The quality state an <c>apple</c> client sees: <c>downloading</c> reads requested, <c>partial</c> available.</summary>
    public static QualityState Apple(QualityState state) => state switch
    {
        QualityState.Downloading => QualityState.Requested,
        QualityState.Partial => QualityState.Available,
        _ => state,
    };

    /// <summary>The serialized state (camelCase enum text), mapped like <see cref="Apple(QualityState)"/>.</summary>
    public static string? AppleState(string? state) =>
        Enum.TryParse<QualityState>(state, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? ViewBlocks.ApiName(Apple(parsed))
            : state;

    private static void Clear(JsonObject entry, IReadOnlyList<string> fields)
    {
        foreach (var field in fields)
            if (entry.ContainsKey(field))
                entry[field] = null;
    }
}
