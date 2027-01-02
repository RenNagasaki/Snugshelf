using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Addons.Plex;

/// <summary>
/// Makes values of Plex fit <see cref="ImportRules"/>, because the host fails a whole run for one value outside them. A key is
/// kept as it is or refused, never changed; numbers and times are handled by <see cref="PlexJson"/>.
/// </summary>
internal static partial class PlexValues
{
    /// <summary>A title or name without control characters, cut to <see cref="ImportRules.MaxTitleLength"/> without splitting a character.</summary>
    public static string? Title(string? text)
    {
        if (text is null)
            return null;
        var clean = text.Any(char.IsControl) ? string.Concat(text.Where(c => !char.IsControl(c))) : text;
        if (clean.Length <= ImportRules.MaxTitleLength)
            return clean;
        var end = ImportRules.MaxTitleLength;
        return clean[..(char.IsHighSurrogate(clean[end - 1]) ? end - 1 : end)];
    }

    /// <summary>The path as Plex sends it; <c>null</c> when it is empty, too long or holds U+0000, never a changed one.</summary>
    public static string? Path(string? path) =>
        string.IsNullOrEmpty(path) || path.Length > ImportRules.MaxPathLength || path.Contains('\0', StringComparison.Ordinal) ? null : path;

    public static string? LibraryKey(string? key) => ImportRules.IsValidLibraryKey(key) ? key : null;

    public static string? ItemKey(string? key) => ImportRules.IsValidItemKey(key) ? key : null;

    public static string? PlayKey(string? key) => ImportRules.IsValidPlayKey(key) ? key : null;

    public static string? AccountKey(string? key) => ImportRules.IsValidAccountKey(key) ? key : null;

    public static string? InstanceKey(string? key) => ImportRules.IsValidSourceInstanceKey(key) ? key : null;

    /// <summary>A token, PIN id or PIN code the host only hands back.</summary>
    public static string? Opaque(string? value) =>
        string.IsNullOrEmpty(value) || value.Length > ImportRules.MaxOpaqueLength || value.Any(char.IsControl) ? null : value;

    public static bool IsExternalId(string provider, string value) =>
        ImportRules.IsValidExternalIdProvider(provider) && ImportRules.IsValidExternalIdValue(value);

    /// <summary>The libraries with a valid key and a fitting name; of two with one key the first counts.</summary>
    public static List<ImportLibrary> Libraries(IEnumerable<ImportLibrary> libraries) =>
        [.. libraries.Where(l => ImportRules.IsValidLibraryKey(l.Key)).DistinctBy(l => l.Key, StringComparer.Ordinal).Select(l => l with { Name = Title(l.Name)! })];

    /// <summary>Once per library with left out entries. Only the number, because an entry is not for the log.</summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} entries of a Plex library were left out, because their key is missing or cannot be stored")]
    public static partial void LogLeftOut(ILogger logger, int count);
}
