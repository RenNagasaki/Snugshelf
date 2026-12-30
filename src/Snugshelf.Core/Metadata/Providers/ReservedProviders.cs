namespace Snugshelf.Core.Metadata.Providers;

/// <summary>
/// A provider id that belongs to one first-party addon at every start, also while that addon is off: what the core
/// needs of the provider when it is not registered. <paramref name="DefaultOrdering"/> is the stored ordering value of its first ordering
/// (<c>null</c> without orderings), <paramref name="IdentityKeys"/> are its identity keys in the provider's order and
/// <paramref name="CatalogueKeyRule"/> is the key rule of its catalogue (<c>null</c> = it serves none).
/// </summary>
public sealed record ReservedProvider(
    string Id,
    string AddonId,
    string? DefaultOrdering,
    IReadOnlyList<string> IdentityKeys,
    Func<string, bool>? CatalogueKeyRule)
{
    /// <summary>Whether the provider reads the files of the library, so ids stored without a search can come from it.</summary>
    public bool ReadsFiles { get; init; }

    /// <summary>Whether <paramref name="key"/> can be a title key of the provider's catalogue; always false without one.</summary>
    public bool IsCatalogueKey(string? key) => key is not null && CatalogueKeyRule?.Invoke(key) == true;
}

/// <summary>The one table of <see cref="ReservedProvider"/>; the loader refuses these ids for every other addon.</summary>
public static class ReservedProviders
{
    public const string TmdbAddonId = "snugshelf.tmdb";
    public const string NfoAddonId = "snugshelf.nfo";

    /// <summary>The TMDB aired order; the Plex import maps <c>tmdbAiring</c> to it.</summary>
    public const string TmdbAiredOrdering = "tmdb.aired";

    private const int MaxNumberLength = 12;

    public static IReadOnlyList<ReservedProvider> All { get; } =
    [
        new("nfo", NfoAddonId, null, [], null) { ReadsFiles = true },
        new("tmdb", TmdbAddonId, TmdbAiredOrdering, ["tmdb", "imdb", "tvdb"], IsPositiveNumber),
    ];

    public static ReservedProvider? Find(string id) => All.FirstOrDefault(p => p.Id == id);

    private static bool IsPositiveNumber(string key) =>
        key.Length is > 0 and <= MaxNumberLength && key[0] != '0' && key.All(char.IsAsciiDigit);
}
