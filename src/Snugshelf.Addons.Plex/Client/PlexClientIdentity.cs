using System.Text.Json;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Plex;

/// <summary>
/// The client identifier plex.tv knows this server by (D155 (h)), a JSON string in the addon store. Created on first use and
/// written only while there is none, then the stored one counts, so two parallel first calls end with the same. The host's data
/// copy writes the same key with the identifier of older images.
/// </summary>
internal sealed class PlexClientIdentity(IAddonStore store)
{
    public const string StoreKey = "client-identifier";

    private string? _known;

    public async Task<string> GetAsync(CancellationToken cancellationToken)
    {
        if (_known is { } known)
            return known;
        var entry = await store.GetAsync(AddonStoreTarget.Global(), StoreKey, cancellationToken).ConfigureAwait(false);
        var stored = TextOf(entry);
        if (stored is null)
        {
            var candidate = JsonSerializer.SerializeToElement("snugshelf-" + Guid.NewGuid().ToString("N"));
            await store.SetAsync(AddonStoreTarget.Global(), StoreKey, candidate, entry?.Version ?? AddonStoreVersions.Absent, cancellationToken).ConfigureAwait(false);
            stored = TextOf(await store.GetAsync(AddonStoreTarget.Global(), StoreKey, cancellationToken).ConfigureAwait(false))
                ?? throw new InvalidOperationException("The client identifier could not be stored.");
        }
        _known = stored;
        return stored;
    }

    private static string? TextOf(AddonStoreEntry? entry) =>
        entry?.Value is { ValueKind: JsonValueKind.String } value && value.GetString() is { Length: > 0 } text ? text : null;
}
