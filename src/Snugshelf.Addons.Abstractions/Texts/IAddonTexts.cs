namespace Snugshelf.Addons.Abstractions.Texts;

/// <summary>
/// The addon's texts (contract 1.3.0, ADDONS.md 5.5) from <c>translations/&lt;lang&gt;.json</c> in its folder: a flat
/// JSON object of key to ICU MessageFormat string, checked at load (an invalid file refuses the addon). Resolvable from
/// the addon's provider. Keys the host reads: <c>libraryTypes.&lt;name&gt;</c> (the label of a library type, <c>en</c>
/// required) and <c>problems.&lt;code&gt;</c> (the <c>detail</c> of a problem the addon answers without one), since 1.8.0 also
/// <c>problems.&lt;code&gt;.&lt;variant&gt;</c>.
/// </summary>
public interface IAddonTexts
{
    /// <summary>The languages with a translations file, ordinal.</summary>
    IReadOnlyList<string> Languages { get; }

    /// <summary>True when the file of exactly <paramref name="language"/> has <paramref name="key"/>.</summary>
    bool Contains(string language, string key);

    /// <summary>
    /// The text of <paramref name="key"/> in <paramref name="language"/> (also its primary subtag, <c>de</c> for
    /// <c>de-AT</c>), else in <c>en</c>, else the key itself; formatted with the CLDR plural rules of the language.
    /// </summary>
    string Format(string language, string key, IReadOnlyDictionary<string, object?>? arguments = null);
}
