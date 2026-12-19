using System.Globalization;
using Snugshelf.Core.Metadata;

namespace Snugshelf.Server.Localization;

/// <summary>The .NET culture that formats numbers and dates of a server language (VIEWS.md 9.2).</summary>
public static class LanguageCultures
{
    private static readonly CultureInfo German = CultureInfo.ReadOnly(new CultureInfo("de-DE"));
    private static readonly CultureInfo English = CultureInfo.ReadOnly(new CultureInfo("en-US"));

    /// <summary><c>de</c> -> <c>de-DE</c>, every other language -> <c>en-US</c>.</summary>
    public static CultureInfo Of(string language) => language == "de" ? German : English;

    /// <summary>The language when the server has texts for it, else <see cref="UiLanguages.Default"/>.</summary>
    public static string Normalize(string? language) => UiLanguages.IsSupported(language) ? language! : UiLanguages.Default;
}
