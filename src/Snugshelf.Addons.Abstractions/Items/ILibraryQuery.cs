namespace Snugshelf.Addons.Abstractions.Items;

/// <summary>Read access to libraries for addons (host service): only libraries the viewer may open, except <see cref="AnyWithSettingAsync"/>.</summary>
public interface ILibraryQuery
{
    /// <summary>Every library the viewer sees, sorted by name.</summary>
    Task<IReadOnlyList<LibrarySummary>> ListAsync(AddonViewer viewer, CancellationToken cancellationToken = default);

    /// <summary>The library, or <c>null</c> when it does not exist or the viewer does not see it.</summary>
    Task<LibrarySummary?> GetAsync(AddonViewer viewer, Guid libraryId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether any library, of any type and visible or not, has the boolean <c>true</c> under <paramref name="settingKey"/>
    /// in its settings (contract 1.9.0), for work outside a request such as a timer. The key is case-sensitive; an absent
    /// or non-boolean value counts as <c>false</c>, and a library that is being deleted does not count. A host since
    /// 1.9.0 always implements it; the default only keeps an addon's own test double compiling.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="settingKey"/> is not 1 to 64 ASCII letters and digits starting with a letter.</exception>
    Task<bool> AnyWithSettingAsync(string settingKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
