using System.Collections.Frozen;

namespace Snugshelf.Core.Metadata;

/// <summary>
/// User language (D162): the WebUI languages a user may choose, the effective language of a user, and the ISO 639-1 list
/// that theme file names and TMDB original languages are checked against.
/// </summary>
public static class UiLanguages
{
    public const string Default = "en";

    public const int MaxCodeLength = 2;

    public static IReadOnlyList<string> Supported { get; } = ["de", "en"];

    public static bool IsSupported(string? language) => language is not null && Supported.Contains(language, StringComparer.Ordinal);

    /// <summary>
    /// The stored language when it is supported, else the base of the server's metadata language when that is supported
    /// (<c>de-DE</c> -> <c>de</c>), else <see cref="Default"/>.
    /// </summary>
    public static string Effective(string? stored, string serverMetadataLanguage)
    {
        ArgumentNullException.ThrowIfNull(serverMetadataLanguage);
        if (IsSupported(stored))
            return stored!;
        var server = MetadataLanguages.Base(serverMetadataLanguage).ToLowerInvariant();
        return IsSupported(server) ? server : Default;
    }

    /// <summary>The lower-case ISO 639-1 code, <c>null</c> for anything else (TMDB <c>xx</c>, <c>cn</c>, ISO 639-2 codes).</summary>
    public static string? ToIso6391(string? code)
    {
        if (code is not { Length: MaxCodeLength })
            return null;
        var lower = code.ToLowerInvariant();
        return Iso6391.Contains(lower) ? lower : null;
    }

    // ISO 639-1 as of 2026 without the withdrawn codes (bh, sh, ...).
    private static readonly FrozenSet<string> Iso6391 = new[]
    {
        "aa", "ab", "ae", "af", "ak", "am", "an", "ar", "as", "av", "ay", "az", "ba", "be", "bg", "bi", "bm", "bn", "bo", "br",
        "bs", "ca", "ce", "ch", "co", "cr", "cs", "cu", "cv", "cy", "da", "de", "dv", "dz", "ee", "el", "en", "eo", "es", "et",
        "eu", "fa", "ff", "fi", "fj", "fo", "fr", "fy", "ga", "gd", "gl", "gn", "gu", "gv", "ha", "he", "hi", "ho", "hr", "ht",
        "hu", "hy", "hz", "ia", "id", "ie", "ig", "ii", "ik", "io", "is", "it", "iu", "ja", "jv", "ka", "kg", "ki", "kj", "kk",
        "kl", "km", "kn", "ko", "kr", "ks", "ku", "kv", "kw", "ky", "la", "lb", "lg", "li", "ln", "lo", "lt", "lu", "lv", "mg",
        "mh", "mi", "mk", "ml", "mn", "mr", "ms", "mt", "my", "na", "nb", "nd", "ne", "ng", "nl", "nn", "no", "nr", "nv", "ny",
        "oc", "oj", "om", "or", "os", "pa", "pi", "pl", "ps", "pt", "qu", "rm", "rn", "ro", "ru", "rw", "sa", "sc", "sd", "se",
        "sg", "si", "sk", "sl", "sm", "sn", "so", "sq", "sr", "ss", "st", "su", "sv", "sw", "ta", "te", "tg", "th", "ti", "tk",
        "tl", "tn", "to", "tr", "ts", "tt", "tw", "ty", "ug", "uk", "ur", "uz", "ve", "vi", "vo", "wa", "wo", "xh", "yi", "yo",
        "za", "zh", "zu",
    }.ToFrozenSet(StringComparer.Ordinal);
}
