namespace Snugshelf.Core.Appearance;

/// <summary>
/// Vokabular des Erscheinungsbilds (D116). Feste Schlüssel statt freier Farben: Jeder Client hält je Schlüssel Werte, die
/// in Hell und Dunkel den Kontrast nach WCAG AA halten. Neue Schlüssel nur ergänzen, nie umbenennen (ältere Clients nehmen
/// für Unbekanntes ihren Standard).
/// </summary>
public static class AppearanceValues
{
    public const int ServerNameMaxLength = 60;

    public static IReadOnlyList<string> Accents { get; } = ["lilac", "mint", "sky", "coral", "honey", "pink"];

    public static IReadOnlyList<string> Modes { get; } = ["dark", "light"];

    public static IReadOnlyList<string> Corners { get; } = ["square", "soft", "round"];

    public static IReadOnlyList<string> Headings { get; } = ["expressive", "neutral"];

    public const string DefaultAccent = "lilac";

    public const string DefaultMode = "dark";

    public const string DefaultCorners = "round";

    public const string DefaultHeadings = "expressive";
}
