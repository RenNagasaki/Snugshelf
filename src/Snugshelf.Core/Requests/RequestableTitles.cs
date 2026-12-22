using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations.Registries;

namespace Snugshelf.Core.Requests;

/// <summary>
/// Which catalogue titles can be requested at one moment (ADDONS.md 9.2, decisions 10 and 15 of plan
/// <c>m8-ext-requests-managers</c>): only the active request backends count. Without any, <c>createRequest</c> answers 409
/// <c>feature.unavailable</c>; a title whose catalogue provider and content kind no active backend serves answers 409
/// <c>media_request.no_target</c>, and views leave the request action out for both. Take one per request.
/// </summary>
public sealed class RequestableTitles
{
    private readonly IReadOnlyList<ServiceCatalogueSupport> _support;
    private readonly IReadOnlySet<(string ContentKind, string Quality)> _defaults;

    /// <param name="anyBackend">At least one request backend is active.</param>
    /// <param name="support">The catalogue support of every active backend.</param>
    /// <param name="defaults">The (content kind, quality) of the default targets on services of active backends serving that content kind.</param>
    public RequestableTitles(bool anyBackend, IReadOnlyList<ServiceCatalogueSupport> support, IReadOnlySet<(string ContentKind, string Quality)> defaults)
    {
        ArgumentNullException.ThrowIfNull(support);
        ArgumentNullException.ThrowIfNull(defaults);
        AnyBackend = anyBackend;
        _support = support;
        _defaults = defaults;
    }

    public static RequestableTitles None { get; } = new(false, [], new HashSet<(string, string)>());

    public bool AnyBackend { get; }

    /// <summary>An active backend accepts titles of the id's catalogue provider for the kind.</summary>
    public bool IsRequestable(DiscoverKind kind, CatalogueId id)
    {
        var contentKind = RequestTargetKeys.ContentKindOf(kind);
        return _support.Any(s => s.ContentKind == contentKind && s.ProviderIds.Contains(id.Provider, StringComparer.Ordinal));
    }

    /// <summary><c>RequestRightsView.HasDefaultTarget</c> (standard) and <c>HasDefault4KTarget</c>.</summary>
    public bool HasDefaultTarget(DiscoverKind kind, bool is4K) =>
        _defaults.Contains((RequestTargetKeys.ContentKindOf(kind), RequestTargetKeys.QualityOf(is4K)));

    /// <summary>Whether a view offers the request action: a request right of either quality on a requestable title.</summary>
    public static bool CanRequest(RequestRightsView rights, bool requestable)
    {
        ArgumentNullException.ThrowIfNull(rights);
        return (rights.CanRequest || rights.CanRequest4K) && requestable;
    }
}

/// <summary>Takes a <see cref="RequestableTitles"/> (implemented in <c>Snugshelf.Integrations</c> over the request backends).</summary>
public interface IRequestableTitleSnapshots
{
    Task<RequestableTitles> TakeAsync(CancellationToken cancellationToken);
}
