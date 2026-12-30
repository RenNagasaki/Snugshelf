using System.Globalization;
using System.Text;

namespace Snugshelf.Addons.Arr;

/// <summary>
/// The *arr tag of a requesting user (D146): Sonarr and Radarr accept only <c>^[a-z0-9-]+$</c>. The suffix is the random
/// tail of the GUIDv7 id, so users created in the same minute still differ. A changed label would tag every user anew.
/// </summary>
internal static class RequestTagLabel
{
    public const int MaxSlugLength = 40;

    public static string For(Guid userId, string userName)
    {
        ArgumentNullException.ThrowIfNull(userName);
        var slug = new StringBuilder(userName.Length);
        foreach (var c in Fold(userName))
        {
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
                slug.Append(c);
            else if (slug.Length > 0 && slug[^1] != '-')
                slug.Append('-');
        }
        var text = slug.ToString().Trim('-');
        if (text.Length > MaxSlugLength)
            text = text[..MaxSlugLength].TrimEnd('-');
        if (text.Length == 0)
            text = "user";
        var id = userId.ToString("N");
        return $"snugshelf-{text}-{id[^8..]}";
    }

    private static string Fold(string text)
    {
        var folded = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormKD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
                continue;
            switch (c)
            {
                case '\u00DF' or '\u1E9E': // sharp s
                    folded.Append("ss");
                    break;
                case '\u00E6' or '\u00C6': // ae ligature
                    folded.Append("ae");
                    break;
                case '\u0153' or '\u0152': // oe ligature
                    folded.Append("oe");
                    break;
                case '\u00F8' or '\u00D8': // o with stroke
                    folded.Append('o');
                    break;
                case '\u0111' or '\u0110': // d with stroke
                    folded.Append('d');
                    break;
                case '\u0142' or '\u0141': // l with stroke
                    folded.Append('l');
                    break;
                default:
                    folded.Append(char.ToLowerInvariant(c));
                    break;
            }
        }
        return folded.ToString();
    }
}
