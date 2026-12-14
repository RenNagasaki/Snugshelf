namespace Snugshelf.Addons.Abstractions.Items;

/// <summary>Read access to libraries for addons (host service): only libraries the viewer may open.</summary>
public interface ILibraryQuery
{
    /// <summary>Every library the viewer sees, sorted by name.</summary>
    Task<IReadOnlyList<LibrarySummary>> ListAsync(AddonViewer viewer, CancellationToken cancellationToken = default);

    /// <summary>The library, or <c>null</c> when it does not exist or the viewer does not see it.</summary>
    Task<LibrarySummary?> GetAsync(AddonViewer viewer, Guid libraryId, CancellationToken cancellationToken = default);
}
