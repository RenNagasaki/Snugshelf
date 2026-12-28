using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Server.Addons.Loading;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// An addon that passed every load check: its own load context and service provider, the committed contributions and
/// the setting values read at load. Disposed (provider, then context unload) by the shutdown step or with the host.
/// </summary>
public sealed class LoadedAddon(
    AddonManifest manifest,
    string folder,
    AddonLoadContext loadContext,
    ServiceProvider services,
    AddonContributions contributions,
    AddonNamedTypes named,
    IReadOnlyDictionary<string, object?> settings,
    AddonStore store,
    AddonTexts texts) : IAsyncDisposable
{
    private int _disposed;

    public string Id => Manifest.Id;

    public AddonManifest Manifest { get; } = manifest;

    public string Folder { get; } = folder;

    public AddonLoadContext LoadContext { get; } = loadContext;

    /// <summary>The addon's own services (its registrations plus the host services of the contract).</summary>
    public ServiceProvider Services { get; } = services;

    public AddonContributions Contributions { get; } = contributions;

    public AddonNamedTypes Named { get; } = named;

    public IReadOnlyDictionary<string, object?> Settings { get; } = settings;

    /// <summary>The addon's standalone store; its <c>Bind</c> gives the one for a core transaction.</summary>
    public AddonStore Store { get; } = store;

    /// <summary>The host side of the addon's transactions; <see cref="AddonTransactions.Bind"/> gives its services for a core transaction.</summary>
    public AddonTransactions Transactions => (AddonTransactions)Services.GetRequiredService<IAddonTransactions>();

    /// <summary>The addon's translations, read and checked at load.</summary>
    public AddonTexts Texts { get; } = texts;

    /// <summary>The registered meter names as the addon's meters carry them: <c>&lt;addonId&gt;.&lt;name&gt;</c>.</summary>
    public IReadOnlyList<string> MeterNames => [.. Contributions.Meters.Select(m => Id + "." + m)];

    /// <summary>A local name with the addon id in front: <c>&lt;addonId&gt;:&lt;name&gt;</c>.</summary>
    public string Prefixed(string name) => Id + ":" + name;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        await Services.DisposeAsync().ConfigureAwait(false);
        LoadContext.Unload();
    }
}
