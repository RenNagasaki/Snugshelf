namespace Snugshelf.Addons.Abstractions.Items;

/// <summary>Users for work outside a request, such as a job (contract 1.8.0, host service).</summary>
public interface IAddonUsers
{
    /// <summary>
    /// The view of the user for <see cref="IItemQuery"/> and <see cref="ILibraryQuery"/>, with the user's own admin right;
    /// <c>null</c> for an unknown user and the system user.
    /// </summary>
    Task<AddonViewer?> GetViewerAsync(Guid userId, CancellationToken cancellationToken = default);
}
