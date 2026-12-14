namespace Snugshelf.Addons.Abstractions.Settings;

/// <summary>
/// The addon's settings registered with <c>AddSetting</c> (host service): <c>Addons:&lt;addonId&gt;:&lt;name&gt;</c> from
/// <c>settings.json</c>, overridden by <c>SNUGSHELF__Addons__&lt;addonId&gt;__&lt;name&gt;</c>, else the default. Values
/// are read and validated once at load; an invalid value refuses the addon.
/// </summary>
public interface IAddonSettings
{
    /// <summary>The value of a registered setting; an unknown name or another type than registered throws <see cref="ArgumentException"/>.</summary>
    T Get<T>(string name);
}
