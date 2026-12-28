using Snugshelf.Addons.Abstractions.Http;

namespace Snugshelf.Server.Addons.Legacy;

/// <summary>
/// Operations the host keeps in its own API and a first-party addon answers (contract 1.8.0): <see cref="Map"/> declares
/// them as normal minimal-API endpoints with route, name, schemas, statuses, authorization, rate limit and
/// <see cref="Views.Enrichment.EnrichedModelMetadata"/>; each body hands the call to <see cref="ILegacyDispatcher"/>.
/// </summary>
public interface ILegacyEndpoints
{
    /// <summary>The addon that answers, an id <c>snugshelf.*</c>.</summary>
    string AddonId { get; }

    /// <summary>Every operation <see cref="Map"/> maps; an operation belongs to exactly one <see cref="ILegacyEndpoints"/>.</summary>
    IReadOnlyList<LegacyOperation> Operations { get; }

    /// <summary>Maps the operations into <paramref name="api"/>, the <c>/api/v1</c> group.</summary>
    void Map(RouteGroupBuilder api);
}

/// <summary>
/// One declared operation. <see cref="Unavailable"/> gives the answer while no loaded addon handles it (for example a
/// redirect of a browser callback); without it the answer is 404 <c>addon.not_found</c>.
/// </summary>
public sealed record LegacyOperation(string Id, Func<HttpContext, AddonResult>? Unavailable = null);
