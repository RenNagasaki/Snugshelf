namespace Snugshelf.Addons.Abstractions.Events;

/// <summary>
/// Publishes the addon's client event types (host service). The host sends <paramref name="payload"/> as
/// <c>&lt;addonId&gt;:&lt;name&gt;</c> to every subscriber the type's visibility rule allows.
/// </summary>
public interface IAddonClientEvents
{
    /// <summary>Publishes a registered type; an unregistered name is refused with <see cref="ArgumentException"/>.</summary>
    void Publish(string name, object payload);
}
