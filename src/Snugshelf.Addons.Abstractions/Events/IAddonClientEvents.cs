namespace Snugshelf.Addons.Abstractions.Events;

/// <summary>
/// Publishes the addon's client event types (host service). The host sends <paramref name="payload"/> as
/// <c>&lt;addonId&gt;:&lt;name&gt;</c> to every subscriber the type's visibility rule allows.
/// </summary>
public interface IAddonClientEvents
{
    /// <summary>Publishes a registered type; an unregistered name is refused with <see cref="ArgumentException"/>.</summary>
    void Publish(string name, object payload);

    /// <summary>
    /// Sends the core event <c>library-changed</c> of <paramref name="libraryId"/> to <paramref name="userId"/> only (contract
    /// 1.8.0), so that user's views of the library reload. An unknown library sends nothing.
    /// </summary>
    /// <exception cref="ArgumentException">The library's type is none this addon registered.</exception>
    Task PublishLibraryChangedAsync(Guid libraryId, Guid userId, CancellationToken cancellationToken = default);
}
