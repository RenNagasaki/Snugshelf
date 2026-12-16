using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Views.Enrichment;

/// <summary>
/// The resolver's data step (VIEWS.md 4.4, 6.4): deep clones of <c>data.items</c>/<c>data.item</c>, each enriched as
/// <c>data.model</c> through <see cref="IModelEnrichment"/>, with the per-entry actions decided by the section's source
/// (<see cref="IEnrichmentRequests.ForSource"/>). The input stays unchanged.
/// </summary>
public sealed class DocumentDataTransform(IModelEnrichment enrichment, IEnrichmentRequests requests) : IDocumentDataTransform
{
    public SectionData Apply(SectionData data, ResolveContext context)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(context);
        var items = data.Items?.DeepClone().AsArray();
        var item = data.Item?.DeepClone().AsObject();
        var request = requests.ForSource(data.Source, context.UserIsAdmin);
        enrichment.ApplyNode(items, data.Model, context, request);
        enrichment.ApplyNode(item, data.Model, context, request);
        return data with { Items = items, Item = item };
    }
}
