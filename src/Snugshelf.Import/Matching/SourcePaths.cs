using System.Globalization;
using System.Text;
using Snugshelf.Core.Import;
using Snugshelf.Core.Paths;

namespace Snugshelf.Import.Matching;

/// <summary>
/// Pfad-Normalisierung je Quell-Plattform (IMPORT „Pfade je Plattform“, Fixtures <c>tests/fixtures/plex/paths/</c>):
/// Trenner auf <c>/</c>, Unicode NFC, auf Windows und macOS zusätzlich case-insensitiv. Einmal für Lauf und Neuabgleich.
/// <list type="bullet">
/// <item><see cref="Normalize"/>: Trenner und NFC, Groß-/Kleinschreibung bleibt. Für die Vorwärts-Abbildung im Lauf
/// (Quellpfad → <see cref="IPathMapper.ToLocal"/>), Mappings über <see cref="NormalizeMappings"/> in dieselbe Form.</item>
/// <item><see cref="Key"/>: Vergleichsschlüssel, gespeichert als <c>ImportSourceItem.SourcePath</c>. Der Neuabgleich bildet
/// lokale Pfade über <see cref="IPathMapper.ToForeign"/> zurück und vergleicht die Schlüssel.</item>
/// </list>
/// </summary>
public static class SourcePaths
{
    /// <summary>Windows-Präfix für lange Pfade, gehört nicht zum Pfad.</summary>
    private const string LongPathPrefix = @"\\?\";

    public static string Normalize(string path, SourcePlatform platform)
    {
        ArgumentNullException.ThrowIfNull(path);
        var value = path;
        if (platform == SourcePlatform.Windows)
        {
            if (value.StartsWith(LongPathPrefix + @"UNC\", StringComparison.OrdinalIgnoreCase))
                value = @"\\" + value[(LongPathPrefix.Length + 4)..];
            else if (value.StartsWith(LongPathPrefix, StringComparison.Ordinal))
                value = value[LongPathPrefix.Length..];
            value = value.Replace('\\', '/');
        }
        return value.Normalize(NormalizationForm.FormC);
    }

    public static bool IsCaseInsensitive(SourcePlatform platform) => platform is SourcePlatform.Windows or SourcePlatform.MacOs;

    /// <summary>Vergleichsschlüssel: <see cref="Normalize"/>, bei case-insensitiven Plattformen in Großbuchstaben (invariant).</summary>
    public static string Key(string path, SourcePlatform platform)
    {
        var normalized = Normalize(path, platform);
        return IsCaseInsensitive(platform) ? normalized.ToUpperInvariant() : normalized;
    }

    /// <summary>Die Quell-Seite (<see cref="PathMapping.From"/>) der Mappings in die Form von <see cref="Normalize"/>.</summary>
    public static IReadOnlyList<PathMapping> NormalizeMappings(IReadOnlyList<PathMapping> mappings, SourcePlatform platform)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        return [.. mappings.Select(m => m with { From = Normalize(m.From, platform) })];
    }

    /// <summary>Vergleich zweier Quellpfade nach der Regel der Plattform.</summary>
    public static bool AreEqual(string a, string b, SourcePlatform platform) =>
        string.Equals(Key(a, platform), Key(b, platform), StringComparison.Ordinal);

    internal static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);
}
