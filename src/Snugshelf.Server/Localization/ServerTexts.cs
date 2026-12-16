using System.Collections.Frozen;
using Jeffijoe.MessageFormat;
using Snugshelf.Core.Metadata;

namespace Snugshelf.Server.Localization;

/// <summary>
/// Server texts in German and English (VIEWS.md 9, wording per <c>docs/sprache.md</c>): ICU MessageFormat patterns from
/// <see cref="ServerTextCatalogue"/>, formatted with the CLDR plural rules and the culture of the language. Keys are
/// the constants of <see cref="TextKeys"/>.
/// </summary>
public interface IServerTexts
{
    /// <summary>The languages that have texts (<c>de</c>, <c>en</c>).</summary>
    IReadOnlyList<string> Languages { get; }

    /// <summary>
    /// The text of <paramref name="key"/> in <paramref name="language"/> (an unknown language counts as English). A key the
    /// language lacks gives the English text in production and throws elsewhere, so tests catch it.
    /// </summary>
    string Format(string language, string key, IReadOnlyDictionary<string, object?>? arguments = null);

    bool Contains(string language, string key);
}

public sealed class ServerTexts : IServerTexts
{
    private readonly ServerTextCatalogue _catalogue;
    private readonly FrozenDictionary<string, MessageFormatter> _formatters;
    private readonly bool _fallBackToEnglish;
    private static readonly IReadOnlyDictionary<string, object?> NoArguments = new Dictionary<string, object?>();

    public ServerTexts(ServerTextCatalogue catalogue, bool fallBackToEnglish)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        _catalogue = catalogue;
        _fallBackToEnglish = fallBackToEnglish;
        _formatters = catalogue.Texts.Keys.ToFrozenDictionary(
            l => l,
            l => new MessageFormatter(useCache: true, culture: LanguageCultures.Of(l)),
            StringComparer.Ordinal);
        Languages = [.. catalogue.Texts.Keys.Order(StringComparer.Ordinal)];
    }

    public IReadOnlyList<string> Languages { get; }

    public bool Contains(string language, string key) =>
        _catalogue.Texts.TryGetValue(language, out var texts) && texts.ContainsKey(key);

    public string Format(string language, string key, IReadOnlyDictionary<string, object?>? arguments = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        var lang = LanguageCultures.Normalize(language);
        if (!Contains(lang, key))
        {
            if (!_fallBackToEnglish)
                throw new KeyNotFoundException($"Server text '{key}' is missing in language '{lang}'.");
            if (!Contains(UiLanguages.Default, key))
                return key;
            lang = UiLanguages.Default;
        }
        var pattern = _catalogue.Texts[lang][key];
        return _formatters[lang].FormatMessage(pattern, arguments ?? NoArguments);
    }
}
