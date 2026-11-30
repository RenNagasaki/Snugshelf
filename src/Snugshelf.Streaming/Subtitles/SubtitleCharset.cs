using System.Collections.Frozen;
using System.Text;

namespace Snugshelf.Streaming.Subtitles;

/// <summary>Text of an external subtitle file after <see cref="SubtitleCharset.Decode"/>.</summary>
/// <param name="Text">The decoded text.</param>
/// <param name="IsUtf8">The bytes were already UTF-8 (with or without BOM) and can be used unchanged.</param>
public sealed record DecodedSubtitle(string Text, bool IsUtf8);

/// <summary>
/// Charset rule for external text subtitles (D134): UTF-8 (BOM allowed) as is, UTF-16 with BOM decoded, anything else
/// with the Windows code page of the track language (1252 when unknown or when the strict decode fails).
/// </summary>
public static class SubtitleCharset
{
    public const int Western = 1252;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly FrozenDictionary<string, int> CodePages = BuildCodePages();

    /// <summary>Windows code page for a language (ISO 639-1, ISO 639-2/B or /T, BCP 47 primary tag), <see cref="Western"/> otherwise.</summary>
    public static int CodePageOf(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
            return Western;
        var primary = language.Trim().ToLowerInvariant().Split('-', '_')[0];
        return CodePages.GetValueOrDefault(primary, Western);
    }

    public static DecodedSubtitle Decode(ReadOnlySpan<byte> bytes, string? language)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) && TryStrict(StrictUtf8, bytes[3..], out var bom))
            return new DecodedSubtitle(bom, IsUtf8: true);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
            return new DecodedSubtitle(Encoding.Unicode.GetString(bytes[2..]), IsUtf8: false);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
            return new DecodedSubtitle(Encoding.BigEndianUnicode.GetString(bytes[2..]), IsUtf8: false);
        if (TryStrict(StrictUtf8, bytes, out var utf8))
            return new DecodedSubtitle(utf8, IsUtf8: true);
        var page = CodePageOf(language);
        if (page != Western && TryStrict(Strict(page), bytes, out var native))
            return new DecodedSubtitle(native, IsUtf8: false);
        return new DecodedSubtitle(Lenient(Western).GetString(bytes), IsUtf8: false);
    }

    private static bool TryStrict(Encoding encoding, ReadOnlySpan<byte> bytes, out string text)
    {
        try
        {
            text = encoding.GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = string.Empty;
            return false;
        }
    }

    private static Encoding Strict(int page)
    {
        var encoding = (Encoding)Lenient(page).Clone();
        encoding.DecoderFallback = DecoderFallback.ExceptionFallback;
        return encoding;
    }

    private static Encoding Lenient(int page) => CodePagesEncodingProvider.Instance.GetEncoding(page)!;

    private static FrozenDictionary<string, int> BuildCodePages()
    {
        var pages = new Dictionary<string, int>(StringComparer.Ordinal);
        void Add(int page, params string[] codes)
        {
            foreach (var code in codes)
                pages[code] = page;
        }
        Add(54936, "zh", "chi", "zho");
        Add(932, "ja", "jpn");
        Add(949, "ko", "kor");
        Add(1251, "ru", "rus", "uk", "ukr", "bg", "bul", "sr", "srp");
        Add(1250, "pl", "pol", "cs", "cze", "ces", "sk", "slo", "slk", "hu", "hun", "hr", "hrv", "sl", "slv", "ro", "rum", "ron");
        Add(1253, "el", "gre", "ell");
        Add(1254, "tr", "tur");
        Add(1255, "he", "heb");
        Add(1256, "ar", "ara", "fa", "per", "fas");
        return pages.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
