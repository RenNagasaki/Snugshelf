using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using Snugshelf.Core.Items;

namespace Snugshelf.Metadata.AgeRatings;

/// <summary>
/// Ergebnis einer Bewertung. <see cref="Age"/> ist die Stufe (0/6/12/16/18) oder <c>null</c>. <see cref="Unmapped"/>:
/// Es gab einen Rohwert, aber keinen Treffer in der Tabelle (zählt für den Hinweis <c>metadata.rating_unmapped</c>).
/// Bekannte Werte ohne Stufe (<c>NR</c>, <c>Unrated</c>) sind kein Fehltreffer.
/// </summary>
public readonly record struct AgeRatingResult(int? Age, bool Unmapped);

/// <summary>
/// Tabellen <c>ContentRating</c> → <c>AgeRating</c> je Land (DATA_MODEL „Altersfreigabe“, D66 Punkt 11). Der Rohwert steht
/// mit Länderpräfix (<c>US:PG-13</c> von TMDB, <c>DE:FSK 12</c> aus Kodi-NFOs) oder ohne (<c>Rated PG-13</c>, <c>FSK 16</c>).
/// Mit Präfix bewertet die Tabelle des Präfix-Landes, ohne Präfix die des Landes der Bibliothek. Unbekanntes Land oder
/// unbekannter Wert → keine Stufe.
/// <para>
/// Zuordnung (Stand 2026-11-20, gegen TMDB <c>GET /3/certification/movie/list</c> und <c>/tv/list</c> geprüft): Empfehlungen
/// ohne Zutrittsgrenze (MPA <c>PG</c>/<c>PG-13</c>, TV Parental Guidelines bis <c>TV-14</c>, BBFC <c>U</c>/<c>PG</c>) auf die
/// Stufe darunter oder gleich, Grenzen (MPA <c>R</c>: unter 17 nur mit Begleitung, <c>NC-17</c>, BBFC <c>12A</c>/<c>12</c>/<c>15</c>/
/// <c>18</c>/<c>R18</c>) auf die Stufe darüber oder gleich, <c>TV-MA</c> (für Erwachsene) → 18. <c>NR</c>, <c>Unrated</c>,
/// <c>Not Rated</c> → keine Stufe. Fixture mit Rohwerten beider Quellen: <c>tests/fixtures/age-ratings/cases.tsv</c>.
/// </para>
/// </summary>
public sealed class AgeRatingTables : IRatingCountryCatalog
{
    /// <summary>Kein Stufe, aber bekannt (in der Tabelle als <c>-</c>).</summary>
    private const int NoStage = -1;

    // Je Zeile „Rohwert = Stufe“, verglichen in der Form von Normalize (Großbuchstaben, ohne Leerzeichen, Bindestriche, Punkte).
    private static readonly Dictionary<string, string> Sources = new(StringComparer.Ordinal)
    {
        // FSK (Kino, Video) und FSF/Jugendmedienschutz (TV): TMDB liefert für DE nur die Zahl.
        ["DE"] = """
            0 = 0
            6 = 6
            12 = 12
            16 = 16
            18 = 18
            FSK 0 = 0
            FSK 6 = 6
            FSK 12 = 12
            FSK 16 = 16
            FSK 18 = 18
            FSK ab 0 = 0
            FSK ab 6 = 6
            FSK ab 12 = 12
            FSK ab 16 = 16
            FSK ab 18 = 18
            ohne Altersbeschränkung = 0
            """,
        // BBFC (Kino, Video, TMDB-TV).
        ["GB"] = """
            U = 0
            Uc = 0
            PG = 6
            12A = 12
            12 = 12
            15 = 16
            18 = 18
            R18 = 18
            """,
        // MPA (Filme) und TV Parental Guidelines (Serien).
        ["US"] = """
            G = 0
            PG = 6
            PG-13 = 12
            R = 18
            NC-17 = 18
            X = 18
            NR = -
            Not Rated = -
            Unrated = -
            TV-Y = 0
            TV-Y7 = 6
            TV-Y7-FV = 6
            TV-G = 0
            TV-PG = 6
            TV-14 = 12
            TV-MA = 18
            """,
    };

    // Präfixe, die NFO-Schreiber statt des ISO-Codes nutzen.
    private static readonly Dictionary<string, string> CountryAliases = new(StringComparer.Ordinal)
    {
        ["UK"] = "GB",
        ["USA"] = "US",
        ["GERMANY"] = "DE",
        ["DEUTSCHLAND"] = "DE",
    };

    private readonly FrozenDictionary<string, FrozenDictionary<string, int>> _tables;

    public AgeRatingTables()
    {
        _tables = Sources.ToFrozenDictionary(s => s.Key, s => Parse(s.Key, s.Value), StringComparer.Ordinal);
        Countries = [.. _tables.Keys.Order(StringComparer.Ordinal)];
    }

    /// <summary>ISO 3166-1 Alpha-2 der Länder mit Tabelle, aufsteigend.</summary>
    public IReadOnlyList<string> Countries { get; }

    public bool HasTable(string country) => _tables.ContainsKey(country);

    /// <summary>Bewertet einen Rohwert, ohne Präfix mit der Tabelle von <paramref name="libraryCountry"/>.</summary>
    public AgeRatingResult Evaluate(string? contentRating, string libraryCountry)
    {
        if (string.IsNullOrWhiteSpace(contentRating))
            return new AgeRatingResult(null, Unmapped: false);
        var (prefix, value) = Split(contentRating);
        var country = prefix ?? libraryCountry?.Trim().ToUpperInvariant() ?? string.Empty;
        if (_tables.TryGetValue(country, out var table) && table.TryGetValue(Normalize(value), out var stage))
            return new AgeRatingResult(stage == NoStage ? null : stage, Unmapped: false);
        return new AgeRatingResult(null, Unmapped: true);
    }

    /// <summary>Länderpräfix (normalisiert auf ISO, <c>UK</c> → <c>GB</c>) und Wert. Ohne Präfix <c>null</c>.</summary>
    public static (string? Country, string Value) Split(string contentRating)
    {
        ArgumentNullException.ThrowIfNull(contentRating);
        var text = contentRating.Trim();
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
            return (null, text);
        var prefix = text[..colon].Trim().ToUpperInvariant();
        if (CountryAliases.TryGetValue(prefix, out var alias))
            prefix = alias;
        return prefix.Length == 2 && prefix.All(char.IsAsciiLetterUpper) ? (prefix, text[(colon + 1)..].Trim()) : (null, text);
    }

    /// <summary>Großbuchstaben, ohne Leerzeichen, <c>-</c>, <c>_</c>, <c>.</c>, <c>:</c>, ohne vorangestelltes „Rated“ (Kodi).</summary>
    internal static string Normalize(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (!char.IsWhiteSpace(c) && c is not ('-' or '_' or '.' or ':'))
                builder.Append(char.ToUpperInvariant(c));
        }
        var normalized = builder.ToString();
        return normalized.StartsWith("RATED", StringComparison.Ordinal) && normalized.Length > 5 ? normalized[5..] : normalized;
    }

    private static FrozenDictionary<string, int> Parse(string country, string source)
    {
        var table = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in source.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var split = line.LastIndexOf('=');
            if (split <= 0)
                throw new InvalidOperationException($"Age rating table {country}: line '{line}' has no '='.");
            var stageText = line[(split + 1)..].Trim();
            var stage = stageText == "-" ? NoStage : int.Parse(stageText, CultureInfo.InvariantCulture);
            if (stage != NoStage && !AgeRatingStages.IsValid(stage))
                throw new InvalidOperationException($"Age rating table {country}: '{stageText}' is not a stage.");
            if (!table.TryAdd(Normalize(line[..split]), stage))
                throw new InvalidOperationException($"Age rating table {country}: '{line[..split].Trim()}' appears twice.");
        }
        return table.ToFrozenDictionary(StringComparer.Ordinal);
    }
}

/// <summary>Wirksame Stufe (DATA_MODEL „Altersfreigabe“): die eigene, sonst die geerbte (Staffel von der Serie, Episode von der Staffel).</summary>
public static class AgeRatingInheritance
{
    public static int? Effective(int? own, int? parentEffective) => own ?? parentEffective;
}
