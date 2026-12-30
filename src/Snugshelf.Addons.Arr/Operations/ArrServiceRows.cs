using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr;

/// <summary>The host's rows as the operations read them; a service of another kind is unknown to them.</summary>
internal static class ArrServiceRows
{
    public static async Task<IReadOnlyList<ServiceRecord>> ListInstancesAsync(this IAddonServices services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        var rows = await services.ListAsync(null, cancellationToken).ConfigureAwait(false);
        return [.. rows.Where(IsInstance)];
    }

    public static async Task<ServiceRecord?> FindInstanceAsync(this IAddonServices services, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        return await services.GetAsync(id, cancellationToken).ConfigureAwait(false) is { } row && IsInstance(row) ? row : null;
    }

    /// <summary>The targets of an instance, none when it was deleted meanwhile.</summary>
    public static async Task<IReadOnlyList<ServiceTargetRecord>> ListTargetsOrNoneAsync(this IAddonServices services, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        try
        {
            return await services.ListTargetsAsync(id, cancellationToken).ConfigureAwait(false);
        }
        catch (AddonServiceException e) when (e.Code == AddonServiceCodes.NotFound)
        {
            return [];
        }
    }

    public static async Task<IReadOnlyList<ArrKindLibrary>> ListKindLibrariesAsync(this IAddonServices services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        var libraries = await services.ListLibrariesAsync(cancellationToken).ConfigureAwait(false);
        return [.. libraries.Select(l => ArrKindLibrary.Of(l.Id, l.ContentKind, l.Folders))];
    }

    private static bool IsInstance(ServiceRecord row) => ArrKinds.TryParse(row.Kind, out _);
}
