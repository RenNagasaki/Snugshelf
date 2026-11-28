using System.Globalization;
using System.Text;
using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Items;

/// <summary>
/// Normalisierte Schlüssel für Sortierung, A–Z und Suche (M2 Welle 0a). Im Code statt in der DB, damit beide Provider
/// dieselbe Reihenfolge haben (ICU, NOCASE und FTS5 falten verschieden). Führende Artikel bleiben (User 2026-11-22).
/// </summary>
public static class TextKeys
{
    /// <summary>Vergleichsform von Genre-, Tag- und Sammlungsnamen (<c>NameKey</c> der Stammzeilen, Filter, Lösch-Regeln).</summary>
    public static string NameKey(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Trim().ToLowerInvariant();
    }

    /// <summary>
    /// Faltet einen Text: NFKD, ohne Diakritika, <c>ß</c> → <c>ss</c>, Kleinbuchstaben (invariant), Leerraum zu einem
    /// Leerzeichen. Grundlage für <see cref="Item.SortKey"/> und <see cref="Item.SearchText"/> und für Suchbegriffe.
    /// </summary>
    public static string Fold(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        var decomposed = text.Normalize(NormalizationForm.FormKD);
        var builder = new StringBuilder(decomposed.Length);
        var space = false;
        foreach (var c in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
                continue;
            if (char.IsWhiteSpace(c))
            {
                space = builder.Length > 0;
                continue;
            }
            if (space)
            {
                builder.Append(' ');
                space = false;
            }
            switch (c)
            {
                case 'ß' or 'ẞ':
                    builder.Append("ss");
                    break;
                case 'æ' or 'Æ':
                    builder.Append("ae");
                    break;
                case 'œ' or 'Œ':
                    builder.Append("oe");
                    break;
                case 'ø' or 'Ø':
                    builder.Append('o');
                    break;
                case 'đ' or 'Đ':
                    builder.Append('d');
                    break;
                case 'ł' or 'Ł':
                    builder.Append('l');
                    break;
                default:
                    builder.Append(char.ToLowerInvariant(c));
                    break;
            }
        }
        return builder.ToString();
    }

    /// <summary>Sortierschlüssel aus <see cref="Item.SortTitle"/>: gefaltet, in Großbuchstaben, ordinal vergleichbar.</summary>
    public static string SortKey(string? sortTitle) => Fold(sortTitle).ToUpperInvariant();

    /// <summary>Suchtext eines Items: Titel, Originaltitel und Sortiertitel gefaltet, ohne Wiederholungen.</summary>
    public static string SearchText(string? title, string? originalTitle, string? sortTitle)
    {
        var parts = new List<string>(3);
        foreach (var part in new[] { Fold(title), Fold(originalTitle), Fold(sortTitle) })
        {
            if (part.Length > 0 && !parts.Contains(part, StringComparer.Ordinal))
                parts.Add(part);
        }
        return string.Join(' ', parts);
    }

    /// <summary>
    /// Gefaltete Wörter mit je einem führenden Leerzeichen (<c>"Jean-Luc Picard"</c> → <c>" jean luc picard"</c>, D124): jedes
    /// Zeichen außer Buchstabe und Ziffer trennt. Ein Wort beginnt mit <c>t</c>, wenn der Schlüssel <c>" " + t</c> enthält.
    /// </summary>
    public static string WordKey(string? text)
    {
        var folded = Fold(text);
        var builder = new StringBuilder(folded.Length + 1);
        var inWord = false;
        foreach (var c in folded)
        {
            if (char.IsLetterOrDigit(c))
            {
                if (!inWord)
                    builder.Append(' ');
                builder.Append(c);
                inWord = true;
            }
            else
            {
                inWord = false;
            }
        }
        return builder.ToString();
    }

    /// <summary>Buchstabe der A–Z-Leiste: <c>A</c> bis <c>Z</c>, alles andere <c>#</c>.</summary>
    public static char Letter(string sortKey)
    {
        ArgumentNullException.ThrowIfNull(sortKey);
        return sortKey.Length > 0 && sortKey[0] is >= 'A' and <= 'Z' ? sortKey[0] : '#';
    }
}
