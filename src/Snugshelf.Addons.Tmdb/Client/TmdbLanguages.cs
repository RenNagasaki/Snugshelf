using System.Collections.Frozen;

namespace Snugshelf.Addons.Tmdb;

/// <summary>Language tags of the metadata (<c>de</c>, <c>de-DE</c>). Without a translation English counts, not the original language (D120).</summary>
internal static class TmdbLanguages
{
    public const string English = "en-US";

    /// <summary>The language without its region: <c>de-DE</c> gives <c>de</c>.</summary>
    public static string Base(string language)
    {
        ArgumentNullException.ThrowIfNull(language);
        var dash = language.IndexOf('-', StringComparison.Ordinal);
        return dash < 0 ? language : language[..dash];
    }

    public static bool IsEnglish(string language) => Base(language) == "en";

    /// <summary>The lower-case ISO 639-1 code, <c>null</c> for anything else (TMDB <c>xx</c>, <c>cn</c>, ISO 639-2 codes).</summary>
    public static string? ToIso6391(string? code)
    {
        if (code is not { Length: 2 })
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
