using System.Collections.Frozen;
using System.Text.Json.Nodes;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Views.Enrichment;

/// <summary>
/// Adds <c>labels</c> and <c>view</c> to serialized models and applies store policy <c>apple</c> and the admin field rule
/// (VIEWS.md 4.4, 6.4, 9.2). One code path for documents (<see cref="DocumentDataTransform"/>) and raw operations
/// (<see cref="ModelEnrichmentFilter"/>).
/// </summary>
public interface IModelEnrichment
{
    /// <summary>
    /// Enriches <paramref name="entry"/> of schema <paramref name="model"/> in place; an unknown model stays unchanged.
    /// <paramref name="request"/> decides the per-entry actions; without it no caller-dependent action appears.
    /// </summary>
    void Apply(JsonObject entry, string model, ResolveContext context, EnrichmentRequest? request = null);

    /// <summary>Like <see cref="Apply"/> for a node that is an entry, a wrapper or an array of either.</summary>
    void ApplyNode(JsonNode? node, string model, ResolveContext context, EnrichmentRequest? request = null);
}

/// <summary>Computes <c>labels</c> and <c>view</c> of one schema and enriches the models nested in it through <see cref="EnrichmentScope"/>.</summary>
public interface IModelEnricher
{
    /// <summary>The schema name (a constant of <see cref="EnrichedModels"/>).</summary>
    string Model { get; }

    void Enrich(JsonObject entry, EnrichmentScope scope);
}

/// <summary>The context of one enrichment call and the way back in for nested models.</summary>
public sealed class EnrichmentScope(ResolveContext context, EnrichmentRequest request, IModelEnrichment enrichment)
{
    public ResolveContext Context { get; } = context;

    public EnrichmentRequest Request { get; } = request;

    public string Language => Context.Language;

    public bool Apple => Context.IsApple;

    /// <summary>The signed-in caller, <c>null</c> when unknown (then no caller-dependent action appears).</summary>
    public Guid? Caller => Request.CallerId;

    /// <summary>Whether <paramref name="userId"/> (a serialized user id) is a known caller.</summary>
    public bool IsCaller(string? userId) => Caller is { } caller && Guid.TryParse(userId, out var id) && id == caller;

    /// <summary>Whether <paramref name="userId"/> is another user than a known caller.</summary>
    public bool IsOtherUser(string? userId) => Caller is { } caller && Guid.TryParse(userId, out var id) && id != caller;

    public void Nested(JsonNode? node, string model) => enrichment.ApplyNode(node, model, Context, Request);

    /// <summary>Enriches nested models with a request that names their parent (a playlist, a collection).</summary>
    public void Nested(JsonNode? node, string model, EnrichmentRequest nested) => enrichment.ApplyNode(node, model, Context, nested);

    /// <summary>Writes the <c>labels</c> and <c>view</c> objects, replacing any present ones.</summary>
    public static void Write(JsonObject entry, LabelSet labels, ModelView view)
    {
        entry[ModelView.LabelsProperty] = labels.ToJson();
        entry[ModelView.Property] = view.ToJson();
    }
}

/// <summary>The texts of a <c>labels</c> object; empty texts are left out.</summary>
public sealed class LabelSet
{
    public const string Separator = " · ";

    private readonly List<(string Key, string Text)> _labels = [];

    public LabelSet Add(string key, string? text)
    {
        if (!string.IsNullOrWhiteSpace(text))
            _labels.Add((key, text));
        return this;
    }

    public JsonObject ToJson()
    {
        var labels = new JsonObject();
        foreach (var (key, text) in _labels)
            labels[key] = text;
        return labels;
    }

    /// <summary>The non-empty parts joined with <see cref="Separator"/>, <c>null</c> when none is left.</summary>
    public static string? Join(params string?[] parts)
    {
        var present = parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        return present.Count == 0 ? null : string.Join(Separator, present);
    }
}

public sealed class ModelEnrichment : IModelEnrichment
{
    private readonly FrozenDictionary<string, IModelEnricher> _enrichers;

    public ModelEnrichment(IEnumerable<IModelEnricher> enrichers)
    {
        ArgumentNullException.ThrowIfNull(enrichers);
        _enrichers = enrichers.ToFrozenDictionary(e => e.Model, StringComparer.Ordinal);
    }

    public void Apply(JsonObject entry, string model, ResolveContext context, EnrichmentRequest? request = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(context);
        request ??= EnrichmentRequest.None;
        if (ModelContainers.All.TryGetValue(model, out var properties))
        {
            var inner = ModelContainers.Scope(model, entry, request);
            foreach (var (property, innerModel) in properties)
                ApplyNode(entry[property], innerModel, context, inner);
            return;
        }
        if (!_enrichers.TryGetValue(model, out var enricher))
            return;
        enricher.Enrich(entry, new EnrichmentScope(context, request, this));
        ModelPolicies.Apply(entry, model, context);
    }

    public void ApplyNode(JsonNode? node, string model, ResolveContext context, EnrichmentRequest? request = null)
    {
        switch (node)
        {
            case JsonObject entry:
                Apply(entry, model, context, request);
                break;
            case JsonArray array:
                foreach (var element in array.OfType<JsonObject>())
                    Apply(element, model, context, request);
                break;
        }
    }
}
