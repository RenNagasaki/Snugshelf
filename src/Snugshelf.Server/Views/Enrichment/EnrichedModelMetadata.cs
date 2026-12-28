namespace Snugshelf.Server.Views.Enrichment;

/// <summary>
/// Endpoint metadata: the operation answers with the enriched schema <paramref name="Model"/>, as
/// <see cref="EnrichedOperations"/> says it for the operations of its list.
/// </summary>
public sealed record EnrichedModelMetadata(string Model)
{
    /// <summary>The enriched model of an endpoint: its metadata, else the list entry of its operation id; <c>null</c> without either.</summary>
    public static string? Of(IEnumerable<object> metadata, string? operationId)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return metadata.OfType<EnrichedModelMetadata>().LastOrDefault()?.Model
            ?? (operationId is not null && EnrichedOperations.All.TryGetValue(operationId, out var model) ? model : null);
    }
}

public static class EnrichedModelMetadataExtensions
{
    /// <summary>Enriches the answer of a named endpoint of the <c>/api/v1</c> group as <paramref name="model"/> and documents it.</summary>
    public static TBuilder WithEnrichedModel<TBuilder>(this TBuilder builder, string model) where TBuilder : IEndpointConventionBuilder
    {
        ArgumentException.ThrowIfNullOrEmpty(model);
        return builder.WithMetadata(new EnrichedModelMetadata(model));
    }
}
