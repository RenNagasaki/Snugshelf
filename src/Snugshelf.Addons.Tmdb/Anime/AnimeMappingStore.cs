using System.Globalization;
using System.Text.Json;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Tmdb;

/// <summary>
/// The mapping AniList id to TMDB title in the global rows <c>anime-mapping/0</c> to <c>anime-mapping/f</c>, by the last hex digit of
/// the AniList id: <c>{ "1": "tv:30991", "2": "movie:149", "3": "4242" }</c>, the last form without a known kind. The row
/// <see cref="LoadedKey"/> holds the time of the load: <c>{ "loadedAt": "2026-12-29T12:00:00+00:00" }</c>.
/// </summary>
internal sealed class AnimeMappingStore(IAddonStore store, IAddonTransactions transactions, AddonContext context)
{
    public const string KeyPrefix = "anime-mapping/";

    public const string LoadedKey = "anime-mapping-loaded";

    public const int MaxAttempts = 5;

    private const int Rows = 16;
    private const string LoadedAt = "loadedAt";
    private const string Tv = "tv:";
    private const string Movie = "movie:";

    /// <summary>AniList id to TMDB title; empty before the first load.</summary>
    public async Task<IReadOnlyDictionary<int, AnimeTmdbId>> GetAsync(CancellationToken cancellationToken)
    {
        var map = new Dictionary<int, AnimeTmdbId>();
        // One page is one query, so a load that commits meanwhile is seen as a whole or not at all.
        var page = await store.ListAsync(AddonStoreTarget.Global(), KeyPrefix, cancellationToken: cancellationToken).ConfigureAwait(false);
        foreach (var row in page.Entries.Where(e => e.Value.ValueKind == JsonValueKind.Object))
        {
            foreach (var pair in row.Value.EnumerateObject())
            {
                if (int.TryParse(pair.Name, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var anilistId) && Parse(pair.Value) is { } id)
                    map[anilistId] = id;
            }
        }
        return map;
    }

    /// <summary>When the stored mapping was loaded, <c>null</c> before the first load.</summary>
    public async Task<DateTimeOffset?> GetLoadedAtAsync(CancellationToken cancellationToken)
    {
        var row = await store.GetAsync(AddonStoreTarget.Global(), LoadedKey, cancellationToken).ConfigureAwait(false);
        return row is { Value.ValueKind: JsonValueKind.Object } && row.Value.TryGetProperty(LoadedAt, out var at)
            && at.ValueKind == JsonValueKind.String && at.TryGetDateTimeOffset(out var loadedAt)
            ? loadedAt
            : null;
    }

    /// <summary>Replaces every row and the time of the load in one transaction; it starts again when another writer was faster.</summary>
    /// <exception cref="InvalidOperationException">The store is full or other writers were always faster; nothing is written.</exception>
    public async Task ReplaceAsync(IReadOnlyDictionary<int, AnimeTmdbId> map, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(map);
        var pairs = Enumerable.Range(0, Rows).ToDictionary(RowKey, _ => new Dictionary<string, string>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var (anilistId, id) in map)
            pairs[RowKey(anilistId)][anilistId.ToString(CultureInfo.InvariantCulture)] = Format(id);
        List<(string RowKey, JsonElement Value)> rows = [];
        foreach (var (rowKey, value) in pairs)
            rows.Add((rowKey, JsonSerializer.SerializeToElement(value)));
        rows.Add((LoadedKey, JsonSerializer.SerializeToElement(new Dictionary<string, DateTimeOffset> { [LoadedAt] = context.TimeProvider.GetUtcNow() })));

        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var status = AddonStoreStatus.Ok;
            var written = await transactions.RunAsync(async (transaction, stop) =>
            {
                status = await WriteAsync(transaction.Store, rows, stop).ConfigureAwait(false);
                return status == AddonStoreStatus.Ok;
            }, cancellationToken).ConfigureAwait(false);
            if (written)
                return;
            if (status == AddonStoreStatus.StoreLimit)
                throw new InvalidOperationException("The anime mapping does not fit into the store of the addon.");
        }
        throw new InvalidOperationException("Other writers of the anime mapping were always faster.");
    }

    private static async Task<AddonStoreStatus> WriteAsync(IAddonStore bound, List<(string RowKey, JsonElement Value)> rows, CancellationToken cancellationToken)
    {
        foreach (var (rowKey, value) in rows)
        {
            var stored = await bound.GetAsync(AddonStoreTarget.Global(), rowKey, cancellationToken).ConfigureAwait(false);
            var result = await bound.SetAsync(AddonStoreTarget.Global(), rowKey, value, stored?.Version ?? AddonStoreVersions.Absent, cancellationToken)
                .ConfigureAwait(false);
            if (!result.IsOk)
                return result.Status;
        }
        return AddonStoreStatus.Ok;
    }

    private static string RowKey(int anilistId) => KeyPrefix + (anilistId & (Rows - 1)).ToString("x", CultureInfo.InvariantCulture);

    private static string Format(AnimeTmdbId id) => id.ContentKind switch
    {
        CatalogueContentKinds.Series => Tv + id.TmdbId,
        CatalogueContentKinds.Movie => Movie + id.TmdbId,
        _ => id.TmdbId,
    };

    private static AnimeTmdbId? Parse(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } text)
            return null;
        var id = text.StartsWith(Tv, StringComparison.Ordinal) ? new AnimeTmdbId(CatalogueContentKinds.Series, text[Tv.Length..])
            : text.StartsWith(Movie, StringComparison.Ordinal) ? new AnimeTmdbId(CatalogueContentKinds.Movie, text[Movie.Length..])
            : new AnimeTmdbId(null, text);
        return id.TmdbId.Length > 0 && id.TmdbId.All(char.IsAsciiDigit) ? id : null;
    }
}
